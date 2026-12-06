using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using System.Text.RegularExpressions;
namespace CleanFin.Alignment;
public sealed class Engine : IDisposable
{
    private readonly InferenceSession session;
    private readonly Dictionary<string,int> vocabulary;
    public string LastDiagnostic {get;private set;}="";
    private List<(string Text,long Start,long End)> Reject(string reason){LastDiagnostic=reason;return new();}
    public Engine(string model,string root)
    {
        using var options=new SessionOptions{IntraOpNumThreads=Math.Clamp(Environment.ProcessorCount/2,1,4),InterOpNumThreads=1};
        vocabulary=System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,int>>(File.ReadAllText(Path.Combine(root,"vocab.json")))??throw new FormatException("Missing vocabulary.");
        if(vocabulary.Count!=32||vocabulary["<pad>"]!=0||vocabulary["|"]!=4||vocabulary.Values.Distinct().Count()!=32||vocabulary.Values.Any(x=>x<0||x>=32))throw new FormatException("Unexpected CTC vocabulary.");
        session=new InferenceSession(model,options);
    }
    public void Dispose()=>session.Dispose();
    private static float[] ReadWave(string path)
    {
        using var r=new BinaryReader(File.OpenRead(path));
        if(new string(r.ReadChars(4))!="RIFF")throw new FormatException("Expected WAV.");
        r.ReadUInt32();if(new string(r.ReadChars(4))!="WAVE")throw new FormatException("Expected WAV.");
        bool format=false;
        while(r.BaseStream.Position+8<=r.BaseStream.Length)
        {
            var tag=new string(r.ReadChars(4));var size=r.ReadUInt32();var end=r.BaseStream.Position+size;
            if(end>r.BaseStream.Length)throw new FormatException("Invalid WAV chunk.");
            if(tag=="fmt "){format=r.ReadUInt16()==1;format &= r.ReadUInt16()==1;format &= r.ReadUInt32()==16000;r.ReadUInt32();r.ReadUInt16();format &= r.ReadUInt16()==16;}
            if(tag=="data"){if(!format||size>960000||size<6400||size%2!=0)throw new FormatException("Invalid PCM audio.");var a=new float[size/2];for(int i=0;i<a.Length;i++)a[i]=r.ReadInt16()/32768f;return a;}
            r.BaseStream.Position=end+(size%2);
        }
        throw new FormatException("Missing PCM data.");
    }
    public List<(string Text,long Start,long End)> Align(string path,string cue,CancellationToken ct)
    {
        LastDiagnostic="";
        cue=Regex.Replace(cue,@"\[[^\]]*\]|\([^)]*\)"," ").Replace('’','\'');
        var words=Regex.Matches(cue.ToUpperInvariant(),@"[A-Z']+").Select(m=>m.Value).ToArray();
        if(words.Length==0||words.Length>100||Regex.IsMatch(cue,@"\d"))return Reject("unsupported or empty subtitle");
        var text=string.Join("|",words);var ids=text.Select(c=>vocabulary.GetValueOrDefault(c.ToString(),-1)).ToArray();
        if(ids.Any(x=>x<4)||ids.Length>400)return Reject("unsupported vocabulary or cue length");
        var a=ReadWave(path);double mean=a.Average(x=>(double)x),sd=Math.Sqrt(a.Average(x=>Math.Pow(x-mean,2))+1e-7);
        for(int i=0;i<a.Length;i++)a[i]=(float)((a[i]-mean)/sd);
        ct.ThrowIfCancellationRequested();
        using var output=session.Run(new[]{NamedOnnxValue.CreateFromTensor("input_values",new DenseTensor<float>(a,new[]{1,a.Length}))});
        var logits=output.First().AsTensor<float>();int frames=logits.Dimensions[1],v=logits.Dimensions[2];
        if(v!=32||frames<ids.Length||frames>2000)return Reject($"invalid output dimensions frames={frames} vocab={v} tokens={ids.Length}");
        var lp=new double[frames,v];
        for(int t=0;t<frames;t++){double max=double.NegativeInfinity;for(int k=0;k<v;k++)max=Math.Max(max,logits[0,t,k]);double sum=0;for(int k=0;k<v;k++)sum+=Math.Exp(logits[0,t,k]-max);for(int k=0;k<v;k++)lp[t,k]=logits[0,t,k]-max-Math.Log(sum);}
        // CTC Viterbi: blank states between characters, free leading/trailing context.
        int n=ids.Length*2+1;var back=new byte[frames,n];var prev=Enumerable.Repeat(double.NegativeInfinity,n).ToArray();prev[0]=0;
        double best=double.NegativeInfinity;int finish=-1,finishState=0;
        for(int t=0;t<frames;t++)
        {
            ct.ThrowIfCancellationRequested();var next=Enumerable.Repeat(double.NegativeInfinity,n).ToArray();next[0]=0;
            for(int j=1;j<n;j++)
            {
                int label=j%2==0?0:ids[j/2];double score=prev[j];byte step=0;
                if(prev[j-1]>score){score=prev[j-1];step=1;}
                if(j>1&&j%2==1&&ids[j/2]!=ids[j/2-1]&&prev[j-2]>score){score=prev[j-2];step=2;}
                // Compare each path against the same all-blank baseline.
                next[j]=score+lp[t,label]-lp[t,0];back[t,j]=step;
            }
            if(next[n-2]>best){best=next[n-2];finish=t;finishState=n-2;}
            prev=next;
        }
        if(finish<0||!double.IsFinite(best))return Reject("no finite CTC path");
        var starts=Enumerable.Repeat(int.MaxValue,ids.Length).ToArray();var ends=new int[ids.Length];var confidence=new double[ids.Length];
        for(int t=finish,j=finishState;t>=0&&j>0;t--){if(j%2==1){int k=j/2;starts[k]=Math.Min(starts[k],t);ends[k]=Math.Max(ends[k],t+1);confidence[k]=Math.Max(confidence[k],Math.Exp(lp[t,ids[k]]));}j-=back[t,j];}
        if(starts.Any(x=>x==int.MaxValue))return Reject("incomplete CTC path");
        var context=confidence.Where((_,i)=>ids[i]!=4).Average();
        if(context<0.50)return Reject($"weak cue confidence={context:F3}");
        var result=new List<(string,long,long)>();int offset=0;
        int accepted=0;
        foreach(var word in words){int last=offset+word.Length-1;var scores=confidence.Skip(offset).Take(word.Length).ToArray();bool valid=scores.Average()>=0.65&&scores.Min()>=0.15; if(valid)accepted++;result.Add((valid?word.ToLowerInvariant():"",starts[offset]*20L,Math.Min(a.Length*1000L/16000,ends[last]*20L+5)));offset=last+2;}
        LastDiagnostic=$"cue confidence={context:F3}; accepted words={accepted}/{words.Length}; frames={frames}";
        return result;
    }
}