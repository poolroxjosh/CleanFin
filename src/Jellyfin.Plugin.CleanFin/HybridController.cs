using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Whisper.net;

namespace Jellyfin.Plugin.CleanFin;

[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("CleanFin/Hybrid")]
public sealed class HybridController(ILibraryManager library, IMediaEncoder encoder) : ControllerBase
{
    private static readonly SemaphoreSlim Gate = new(1);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(30) };
    private static readonly string[] Models = ["tiny.en","base.en","small.en"];
    private static string ModelPath(string model)
    {
        if (!Models.Contains(model)) throw new FormatException("Unknown model.");
        return Path.Combine(Plugin.Instance!.RecordDirectory,"models","ggml-"+model+".bin");
    }
    [HttpGet("models")]
    public IActionResult ListModels() => Ok(Models.Select(m=>new { id=m, installed=System.IO.File.Exists(ModelPath(m)), bytes=System.IO.File.Exists(ModelPath(m))?new FileInfo(ModelPath(m)).Length:0 }));
    [HttpPut("models/{model}")]
    public async Task<IActionResult> Install(string model,CancellationToken ct)
    {
        if (!Models.Contains(model)) return BadRequest("Unknown model.");
        if (!await Gate.WaitAsync(0,ct)) return Conflict("Another model or analysis operation is running.");
        var path=ModelPath(model); var temp=path+".partial";
        try
        {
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
        try{System.IO.File.Delete(ModelPath(model));return Ok();}finally{Gate.Release();}
    }
    private static void PrepareRuntime()
    {
        var pluginDir=Path.GetDirectoryName(typeof(HybridController).Assembly.Location)!;
        var root=Path.Combine(Plugin.Instance!.RecordDirectory,"runtime-1.9.1-package2");
        if(!System.IO.File.Exists(Path.Combine(root,"ready")))
        {
            var staging=root+"-"+Guid.NewGuid().ToString("N");
            try
            {
                Directory.CreateDirectory(staging);
                System.IO.Compression.ZipFile.ExtractToDirectory(Path.Combine(pluginDir,"whisper-native.zip"),staging);
                System.IO.File.WriteAllText(Path.Combine(staging,"ready"),"1");
                if(Directory.Exists(root))Directory.Delete(root,true);
                Directory.Move(staging,root);
            }
            finally { if(Directory.Exists(staging))Directory.Delete(staging,true); }
        }
        Whisper.net.LibraryLoader.RuntimeOptions.LibraryPath=Path.Combine(root,"anchor");
        Whisper.net.LibraryLoader.RuntimeOptions.RuntimeLibraryOrder=[Whisper.net.LibraryLoader.RuntimeLibrary.Cpu,Whisper.net.LibraryLoader.RuntimeLibrary.CpuNoAvx];
    }
    public sealed class RefineRequest { public string Model {get;set;}="base.en"; public int ContextMs {get;set;}=2000; }
    [HttpPost("{item:guid}/refine")]
    public async Task<IActionResult> Refine(Guid item,[FromBody] RefineRequest request,CancellationToken ct)
    {
        if(!Models.Contains(request.Model)||request.ContextMs<500||request.ContextMs>5000)return BadRequest("Invalid model or context.");
        if(!await Gate.WaitAsync(0,ct))return Conflict("Another operation is running.");
        try
        {
            var record=RecordEngine.Load(item);
            if(!System.IO.File.Exists(ModelPath(request.Model)))return BadRequest("Install the selected model first.");
            var media=library.GetItemById(item);
            // Restrict initial experiment to the primary local file; never accept a client path.
            if(media is null||record.MediaSourceId!=item||!System.IO.File.Exists(media.Path)||!media.GetMediaStreams().Any(s=>s.Index==record.AudioStreamIndex&&s.Type==MediaStreamType.Audio))return BadRequest("Hybrid analysis currently requires the primary local media source and a valid audio track.");
            var candidates=record.Events.Where(e=>e.TimingPrecision=="cue"&&e.TimingSource=="subtitle").OrderBy(e=>e.StartMs).ToList();
            if(candidates.Count==0)return Ok(record);
            PrepareRuntime();
            using var factory=WhisperFactory.FromPath(ModelPath(request.Model));
            using var processor=factory.CreateBuilder().WithLanguage("en").WithThreads(Math.Clamp(Environment.ProcessorCount/2,1,4)).WithNoContext().WithTokenTimestamps().SplitOnWord().WithMaxSegmentLength(1).Build();
            var windows=new List<(long Start,long End,List<FilterEvent> Events)>();
            foreach(var e in candidates)
            {
                long start=Math.Max(0,e.StartMs-request.ContextMs),end=e.EndMs+request.ContextMs;
                if(end-start>30000)continue;
                if(windows.Count>0&&start<=windows[^1].End&&end-windows[^1].Start<=30000){var w=windows[^1];w.Events.Add(e);windows[^1]=(w.Start,Math.Max(w.End,end),w.Events);}
                else windows.Add((start,end,new List<FilterEvent>{e}));
            }
            foreach(var w in windows)
            {
                ct.ThrowIfCancellationRequested();
                var temp=Path.Combine(Plugin.Instance!.RecordDirectory,Guid.NewGuid().ToString("N")+".wav");
                try
                {
                    var psi=new ProcessStartInfo(encoder.EncoderPath){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true};
                    foreach(var arg in new[]{"-nostdin","-v","error","-ss",(w.Start/1000m).ToString(CultureInfo.InvariantCulture),"-i",media.Path,"-t",((w.End-w.Start)/1000m).ToString(CultureInfo.InvariantCulture),"-map","0:"+record.AudioStreamIndex,"-vn","-ac","1","-ar","16000","-c:a","pcm_s16le","-y",temp})psi.ArgumentList.Add(arg);
                    using var process=Process.Start(psi)??throw new IOException("FFmpeg failed to start.");
                    var stderr=process.StandardError.ReadToEndAsync();
                    try{await process.WaitForExitAsync(ct);}catch(OperationCanceledException){if(!process.HasExited)process.Kill(true);await process.WaitForExitAsync();throw;}
                    await stderr;if(process.ExitCode!=0)continue;
                    var words=new List<(string Text,long Start,long End)>();
                    await using(var audio=System.IO.File.OpenRead(temp))
                    await foreach(var segment in processor.ProcessAsync(audio,ct))
                    {
                        var word=Regex.Replace(segment.Text.Trim().ToLowerInvariant(),@"^[^\p{L}\p{N}]+|[^\p{L}\p{N}]+$","");
                        var start=w.Start+(long)segment.Start.TotalMilliseconds;var end=w.Start+(long)segment.End.TotalMilliseconds;
                        if(end>start&&end<=w.End&&start>=w.Start)words.Add((word,start,end));
                    }
                    foreach(var e in w.Events)
                    {
                        var term=e.ContentId["language.en.".Length..];
                        if(term.Contains('-'))continue; // retain phrase cues until phrase alignment is implemented
                        var hits=words.Where(x=>x.Text==term&&x.Start>=e.StartMs&&x.End<=e.EndMs&&x.End-x.Start<=1500).ToList();
                        // Multiple or uncertain matches retain the full cue.
                        if(hits.Count!=1)continue;
                        e.StartMs=hits[0].Start;e.EndMs=hits[0].End;e.TimingSource="whisper-"+request.Model;e.TimingPrecision="word-estimate";
                    }
                }
                catch(OperationCanceledException){throw;}
                catch(Exception){ /* preserve original cue on extraction or inference failure */ }
                finally{System.IO.File.Delete(temp);}
            }
            ct.ThrowIfCancellationRequested();
            record.RecordRevision=checked(record.RecordRevision+1);record.AnalyzerVersion="hybrid-1/"+request.Model;
            RecordEngine.Save(record,true);return Ok(record);
        }
        catch(OperationCanceledException){throw;}
        catch(Exception ex){return BadRequest("Hybrid analysis failed: "+ex.GetType().Name+" — "+ex.Message);}
        finally{Gate.Release();}
    }
}
