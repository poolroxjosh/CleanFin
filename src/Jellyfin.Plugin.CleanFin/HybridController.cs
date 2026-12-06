using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Runtime.Loader;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CleanFin;

[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("CleanFin/Hybrid")]
public sealed class HybridController(MediaSelections selections, IMediaEncoder encoder, ILogger<HybridController> logger, Microsoft.Extensions.Hosting.IHostApplicationLifetime lifetime) : ControllerBase
{
    private static readonly SemaphoreSlim Gate = new(1);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(30) };
    private static readonly string[] Models = ["tiny.en","base.en","small.en","alignment.en"];
    private static string ModelPath(string model)
    {
        if (!Models.Contains(model)) throw new FormatException("Unknown model.");
        return Path.Combine(Plugin.Instance!.RecordDirectory,"models",model=="alignment.en"?"alignment.en.onnx":"ggml-"+model+".bin");
    }
    [HttpGet("models")]
    public IActionResult ListModels() => Ok(Models.Select(m=>new { id=m, installed=System.IO.File.Exists(ModelPath(m))&&(m!="alignment.en"||System.IO.File.Exists(Path.Combine(AlignmentRoot,"vocab.json"))), bytes=System.IO.File.Exists(ModelPath(m))?new FileInfo(ModelPath(m)).Length:0 }));
    [HttpPut("models/{model}")]
    public async Task<IActionResult> Install(string model,CancellationToken ct)
    {
        if (!Models.Contains(model)) return BadRequest("Unknown model.");
        if (!await Gate.WaitAsync(0,ct)) return Conflict("Another model or analysis operation is running.");
        var path=ModelPath(model); var temp=path+".partial";
        try
        {
            if(model=="alignment.en"){await InstallAlignment(ct);return Ok();}
            if(System.IO.File.Exists(path)) return Ok();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var response=await Http.GetAsync("https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-"+model+".bin",HttpCompletionOption.ResponseHeadersRead,ct);
            response.EnsureSuccessStatusCode();
            var expected=model switch {"tiny.en"=>77704715L,"base.en"=>147964211L,_=>487614201L};
            // Check bounded download and GGML magic; no claim of cryptographic verification.
            await using(var output=System.IO.File.Create(temp))
            await using(var input=await response.Content.ReadAsStreamAsync(ct))
            {
                var buffer=new byte[65536]; long total=0; int n;
                while((n=await input.ReadAsync(buffer,ct))>0){total+=n;if(total>expected+1000000)throw new IOException("Unexpected model size.");await output.WriteAsync(buffer.AsMemory(0,n),ct);}
                if(total<expected-1000000)throw new IOException("Incomplete model.");
            }
            using(var check=System.IO.File.OpenRead(temp)){using var reader=new BinaryReader(check);if(reader.ReadUInt32()!=0x67676d6c)throw new IOException("Invalid GGML model.");}
            System.IO.File.Move(temp,path,true);return Ok();
        }
        catch(OperationCanceledException){throw;}
        catch(Exception){return BadRequest("Model download failed or invalid model file.");}
        finally{try{System.IO.File.Delete(temp);}finally{Gate.Release();}}
    }
    [HttpDelete("models/{model}")]
    public async Task<IActionResult> Delete(string model,CancellationToken ct)
    {
        if(!Models.Contains(model))return BadRequest("Unknown model.");
        if(!await Gate.WaitAsync(0,ct))return Conflict("Model or analysis in use.");
        try{System.IO.File.Delete(ModelPath(model));if(model=="alignment.en"&&Directory.Exists(AlignmentRoot))Directory.Delete(AlignmentRoot,true);return Ok();}finally{Gate.Release();}
    }
    private static string AlignmentRoot=>Path.Combine(Plugin.Instance!.RecordDirectory,"alignment-runtime-2");
    private static async Task Download(string url,string path,long max,CancellationToken ct)
    {
        using var response=await Http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,ct);response.EnsureSuccessStatusCode();
        await using var input=await response.Content.ReadAsStreamAsync(ct);await using var output=System.IO.File.Create(path);
        var buffer=new byte[65536];long total=0;int n;while((n=await input.ReadAsync(buffer,ct))>0){total+=n;if(total>max)throw new IOException("Download too large.");await output.WriteAsync(buffer.AsMemory(0,n),ct);}
        if(total<100000)throw new IOException("Incomplete download.");
    }
    private static async Task InstallAlignment(CancellationToken ct)
    {
        if(!OperatingSystem.IsLinux()||RuntimeInformation.ProcessArchitecture!=Architecture.X64)throw new PlatformNotSupportedException("Experimental alignment supports Linux x64 only.");
        var model=ModelPath("alignment.en");Directory.CreateDirectory(Path.GetDirectoryName(model)!);
        var stage=AlignmentRoot+"-"+Guid.NewGuid().ToString("N");var zip=stage+".zip";var temp=model+".partial";
        try{
            if(!Directory.Exists(AlignmentRoot)){
                await Download("https://github.com/poolroxjosh/CleanFin/releases/download/v0.0.7.9/alignment-linux-x64.zip",zip,200000000,ct);
                System.IO.Compression.ZipFile.ExtractToDirectory(zip,stage);Directory.Move(stage,AlignmentRoot);
            }
            if(!System.IO.File.Exists(model)){await Download("https://huggingface.co/Xenova/wav2vec2-base-960h/resolve/main/onnx/model_quantized.onnx",temp,110000000,ct);System.IO.File.Move(temp,model);}
        }finally{System.IO.File.Delete(zip);System.IO.File.Delete(temp);if(Directory.Exists(stage))Directory.Delete(stage,true);}
    }
    private static string PrepareRuntime()
    {
        var pluginDir=Path.GetDirectoryName(typeof(HybridController).Assembly.Location)!;
        var root=Path.Combine(Plugin.Instance!.RecordDirectory,"runtime-1.9.1-package6");
        if(!System.IO.File.Exists(Path.Combine(root,"ready")))
        {
            var staging=root+"-"+Guid.NewGuid().ToString("N");
            try
            {
                Directory.CreateDirectory(staging);
                System.IO.Compression.ZipFile.ExtractToDirectory(Path.Combine(pluginDir,"whisper-engine.zip"),staging);
                System.IO.File.WriteAllText(Path.Combine(staging,"ready"),"1");
                if(Directory.Exists(root))Directory.Delete(root,true);
                Directory.Move(staging,root);
            }
            finally { if(Directory.Exists(staging))Directory.Delete(staging,true); }
        }
        return root;
    }
    private sealed class EngineContext(string root) : AssemblyLoadContext("CleanFin optional speech engine",false)
    {
        protected override IntPtr LoadUnmanagedDll(string name){var p=Path.Combine(root,"runtimes","linux-x64","native","lib"+name+".so");return System.IO.File.Exists(p)?LoadUnmanagedDllFromPath(p):IntPtr.Zero;}
        protected override System.Reflection.Assembly? Load(System.Reflection.AssemblyName name)
        {
            var path=Path.Combine(root,name.Name+".dll");
            return System.IO.File.Exists(path)?LoadFromAssemblyPath(path):null;
        }
    }
    private static EngineContext? engineContext;
    private IDisposable OpenEngine(string model)
    {
        if(model=="alignment.en"){
            var context=new EngineContext(AlignmentRoot);
            var alignmentAssembly=context.LoadFromAssemblyPath(Path.Combine(AlignmentRoot,"CleanFin.Alignment.dll"));
            return (IDisposable)Activator.CreateInstance(alignmentAssembly.GetType("CleanFin.Alignment.Engine",true)!,ModelPath(model),AlignmentRoot)!;
        }
        var root=PrepareRuntime();
        logger.LogInformation("CleanFin optional runtime: {OS} {Arch}; AVX2={Avx}; files={Files}",RuntimeInformation.OSDescription,RuntimeInformation.ProcessArchitecture,System.Runtime.Intrinsics.X86.Avx2.IsSupported,string.Join(",",Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).Select(p=>Path.GetRelativePath(root,p))));
        engineContext??=new EngineContext(root);
        var whisperAssembly=engineContext.LoadFromAssemblyPath(Path.Combine(root,"CleanFin.SpeechEngine.dll"));
        return (IDisposable)Activator.CreateInstance(whisperAssembly.GetType("CleanFin.SpeechEngine.Engine",true)!,ModelPath(model),root)!;
    }
    [HttpPost("test/{model}")]
    public async Task<IActionResult> Test(string model,CancellationToken ct)
    {
        if(!Models.Contains(model)||!System.IO.File.Exists(ModelPath(model)))return BadRequest("Install selected model first.");
        if(!await Gate.WaitAsync(0,ct))return Conflict("Another operation is running.");
        try{using var engine=OpenEngine(model);return Ok(new {ready=true});}
        catch(Exception ex){logger.LogError(ex,"CleanFin optional engine test failed");return BadRequest(ex.GetBaseException().Message);}
        finally{Gate.Release();}
    }
    public sealed class RefineRequest { public string Model {get;set;}="base.en"; public int ContextMs {get;set;}=2000; public Guid? Source {get;set;} public int? Audio {get;set;} }
    private sealed class Job
    {
        public Guid Id {get;}=Guid.NewGuid();
        public Guid Item {get;init;}
        public Guid? Source {get;init;}
        public int? Audio {get;init;}
        public string Model {get;init;}="";
        public CancellationTokenSource Stop {get;init;}=new();
        public volatile string State="running";
        public volatile int Total, Done, Refined, Failed;
        public string? Error;
    }
    private static readonly object JobLock=new();
    private static Job? current;
    [HttpGet("job")]
    public IActionResult Status()
    {
        lock(JobLock) return Ok(current is null ? null : Snapshot(current));
    }
    private static object Snapshot(Job j)=>new {id=j.Id,item=j.Item,source=j.Source,audio=j.Audio,model=j.Model,state=j.State,total=j.Total,done=j.Done,refined=j.Refined,failed=j.Failed,error=j.Error};
    [HttpPost("job/{id:guid}/cancel")]
    public IActionResult Cancel(Guid id)
    {
        lock(JobLock){if(current is null||current.Id!=id||current.State!="running")return NotFound();current.Stop.Cancel();return Ok();}
    }
    [HttpPost("{item:guid}/refine")]
    public IActionResult Start(Guid item,[FromBody] RefineRequest request)
    {
        lock(JobLock)
        {
            if(current?.State=="running")return Conflict("Analysis already running.");
            var job=new Job{Item=item,Source=request.Source,Audio=request.Audio,Model=request.Model,Stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping)};
            current=job;
            _=Task.Run(async ()=>{
                try {
                    var result=await Refine(item,request,job,job.Stop.Token);
                    if(result is ObjectResult o && o.StatusCode>=400){job.Error=o.Value?.ToString();job.State="failed";}
                    else job.State="completed";
                } catch(OperationCanceledException){job.State="cancelled";}
                catch(Exception ex){job.Error=ex.GetBaseException().Message;job.State="failed";logger.LogError(ex,"CleanFin background analysis failed");}
            });
            return Accepted(Snapshot(job));
        }
    }
    private async Task<IActionResult> Refine(Guid item,RefineRequest request,Job job,CancellationToken ct)
    {
        if(!Models.Contains(request.Model)||request.ContextMs<500||request.ContextMs>5000)return BadRequest("Invalid model or context.");
        if(!await Gate.WaitAsync(0,ct))return Conflict("Another operation is running.");
        try
        {
            if (!System.IO.File.Exists(ModelPath(request.Model))) return BadRequest("Install the selected model first.");
            if (request.Source.HasValue != request.Audio.HasValue) return BadRequest("Select a video version and audio track.");
            var previous = request.Source is null ? RecordEngine.Load(item) : null;
            var source = request.Source ?? previous!.MediaSourceId;
            var audio = request.Audio ?? previous!.AudioStreamIndex;
            var media = selections.Resolve(item, source, audio);
            var binding = request.Source.HasValue ? media.AnalysisBinding : null;
            var record = previous ?? RecordEngine.LoadAnalysis(item, source, audio, media.AnalysisBinding);
            if (record is null) return NotFound("Detect profanity for this track first.");
            var original = System.Text.Json.JsonSerializer.Serialize(record, RecordEngine.Json);
            var candidates=record.Events.Where(e=>(e.TimingPrecision=="cue"&&e.TimingSource=="subtitle") || (e.OriginalCueStartMs.HasValue && e.OriginalCueEndMs.HasValue && e.TimingPrecision=="word-estimate")).OrderBy(e=>e.OriginalCueStartMs??e.StartMs).ToList();
            if(candidates.Count==0)return Ok(record);
            using var engine=OpenEngine(request.Model);
            var alignment=request.Model=="alignment.en";
            if(alignment&&candidates.Any(e=>string.IsNullOrWhiteSpace(e.CueText)))return BadRequest("Rescan subtitles to retain cue text before alignment.");
            var recognize=engine.GetType().GetMethod("Recognize");
            var align=engine.GetType().GetMethod("Align");
            var windows=new List<(long Start,long End,List<FilterEvent> Events)>();
            foreach(var e in candidates)
            {
                long start=Math.Max(0,(e.OriginalCueStartMs??e.StartMs)-request.ContextMs),end=(e.OriginalCueEndMs??e.EndMs)+request.ContextMs;
                if(end-start>30000)continue;
                if(!alignment&&windows.Count>0&&start<=windows[^1].End&&end-windows[^1].Start<=30000){var w=windows[^1];w.Events.Add(e);windows[^1]=(w.Start,Math.Max(w.End,end),w.Events);}
                else windows.Add((start,end,new List<FilterEvent>{e}));
            }
            int analyzed=0,failed=0,refined=0;
            job.Total=windows.Count;
            foreach(var w in windows)
            {
                ct.ThrowIfCancellationRequested();
                var temp=Path.Combine(Plugin.Instance!.RecordDirectory,Guid.NewGuid().ToString("N")+".wav");
                try
                {
                    var psi=new ProcessStartInfo(encoder.EncoderPath){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true};
                    foreach(var arg in new[]{"-nostdin","-v","error","-ss",(w.Start/1000m).ToString(CultureInfo.InvariantCulture),"-i",media.Path,"-t",((w.End-w.Start)/1000m).ToString(CultureInfo.InvariantCulture),"-map","0:a:"+media.AudioOrdinal,"-vn","-sn","-dn","-ac","1","-ar","16000","-c:a","pcm_s16le","-f","wav","-y",temp})psi.ArgumentList.Add(arg);
                    if(media.HasCenterChannel){psi.ArgumentList.Insert(psi.ArgumentList.Count-1,"-af");psi.ArgumentList.Insert(psi.ArgumentList.Count-1,"pan=mono|c0=FC");}
                    logger.LogInformation("CleanFin extracting audio stream={Stream} start={Start} end={End}",audio,w.Start,w.End);
                    using var process=Process.Start(psi)??throw new IOException("FFmpeg failed to start.");
                    var stderr=process.StandardError.ReadToEndAsync();
                    try{await process.WaitForExitAsync(ct);}catch(OperationCanceledException){if(!process.HasExited)process.Kill(true);await process.WaitForExitAsync();throw;}
                    var error=await stderr;if(process.ExitCode!=0){failed++;logger.LogWarning("CleanFin audio extraction failed: {Error}",error);continue;}
                    var relative=alignment?(List<(string Text,long Start,long End)>)align!.Invoke(engine,new object[]{temp,w.Events[0].CueText!,ct})!:await (Task<List<(string Text,long Start,long End)>>)recognize!.Invoke(engine,new object[]{temp,ct})!;
                    if(alignment)logger.LogInformation("CleanFin alignment diagnostic: {Reason}",engine.GetType().GetProperty("LastDiagnostic")?.GetValue(engine));
                    analyzed++;
                    var words=relative.Select(x=>(x.Text,Start:w.Start+x.Start,End:w.Start+x.End)).Where(x=>x.End>x.Start&&x.End<=w.End&&x.Start>=w.Start).ToList();
                    foreach(var e in w.Events)
                    {
                        var term=e.ContentId["language.en.".Length..];
                        var cueStart=e.OriginalCueStartMs??e.StartMs;
                        var cueEnd=e.OriginalCueEndMs??e.EndMs;
                        var hits = new List<(long Start, long End)>();
                        for (var startIndex = 0; startIndex < words.Count; startIndex++)
                        {
                            var first = words[startIndex];
                            if (first.Start < cueStart - 350 || first.Start >= cueEnd) continue;
                            for (var endIndex = startIndex; endIndex < words.Count && endIndex - startIndex < 4; endIndex++)
                            {
                                var last = words[endIndex];
                                if (last.End > cueEnd + 350 || last.End - first.Start > 1500 * (endIndex - startIndex + 1)
                                    || endIndex > startIndex && (last.Start - words[endIndex - 1].End > 500 || last.Start < words[endIndex - 1].Start))
                                    break;
                                var phrase = string.Join(' ', words.Skip(startIndex).Take(endIndex - startIndex + 1).Select(word => word.Text));
                                if (last.End > cueStart && WordDictionary.Normalize(phrase) == term)
                                    hits.Add((first.Start, last.End));
                            }
                        }
                        // Avoid narrowing repeated or ambiguous occurrences.
                        if(hits.Count!=1)
                        {
                            logger.LogInformation("CleanFin refinement fallback cue={Start}-{End} recognizedSegments={Count} matchingCandidates={Hits}",cueStart,cueEnd,words.Count,hits.Count);
                            continue;
                        }
                        e.OriginalCueStartMs=cueStart;e.OriginalCueEndMs=cueEnd;
                        e.StartMs=hits[0].Start;e.EndMs=hits[0].End;e.TimingSource=alignment?"ctc-alignment":"whisper-"+request.Model;e.TimingPrecision="word-estimate";refined++;
                        logger.LogInformation("CleanFin refined cue={Start}-{End} to={WordStart}-{WordEnd}",cueStart,cueEnd,e.StartMs,e.EndMs);
                    }
                }
                catch(OperationCanceledException){throw;}
                catch(Exception ex){failed++;logger.LogWarning(ex,"CleanFin hybrid window failed; retaining cue");}
                finally{System.IO.File.Delete(temp);job.Done++;job.Refined=refined;job.Failed=failed;}
            }
            ct.ThrowIfCancellationRequested();
            logger.LogInformation("CleanFin hybrid summary: analyzed={Analyzed} failed={Failed} refined={Refined}",analyzed,failed,refined);
            if(!media.FileMatches())return Conflict("The video file changed during analysis.");
            if(analyzed==0)return BadRequest("No audio windows successfully analyzed. Existing record retained. See server logs.");
            if(refined==0)return Ok(record);
            record.RecordRevision=checked(record.RecordRevision+1);record.AnalyzerVersion="hybrid-1/"+request.Model;
            if(!RecordEngine.TryReplace(record,original,binding))return Conflict("Record changed during analysis; results not saved.");return Ok(record);
        }
        catch(OperationCanceledException){throw;}
        catch(Exception ex){logger.LogError(ex,"CleanFin optional engine failed on {OS} {Arch}",RuntimeInformation.OSDescription,RuntimeInformation.ProcessArchitecture);return BadRequest("Hybrid analysis failed: "+ex.GetBaseException().Message);}
        finally{Gate.Release();}
    }
}
