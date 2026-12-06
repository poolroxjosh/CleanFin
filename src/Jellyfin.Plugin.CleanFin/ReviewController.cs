using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace Jellyfin.Plugin.CleanFin;

[ApiController]
[Authorize(Policy="RequiresElevation")]
[Route("CleanFin/Review")]
public sealed class ReviewController(ILibraryManager library, IMediaEncoder encoder, MediaSelections selections):ControllerBase
{
    private static readonly SemaphoreSlim PreviewGate=new(1);
    [HttpGet("{item:guid}/{source:guid}/{audio:int}/clip")]
    public async Task<IActionResult> Clip(Guid item, Guid source, int audio, long startMs, long endMs, CancellationToken ct)
    {
        if (!await PreviewGate.WaitAsync(TimeSpan.FromSeconds(2), ct)) return Conflict("Another audio clip is loading. Try again in a moment.");
        var temp = Path.Combine(Path.GetTempPath(), $"cleanfin-{Guid.NewGuid():N}.wav");
        try
        {
            var media = selections.Resolve(item, source, audio);
            if (startMs < 0 || endMs <= startMs || endMs > media.Identity.RuntimeMs || endMs - startMs > 30000)
                return BadRequest("Choose a clip of up to 30 seconds within the media runtime.");
            static string Seconds(long ms) => (ms / 1000m).ToString(CultureInfo.InvariantCulture);
            var info = new ProcessStartInfo(encoder.EncoderPath)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
            };
            foreach (var arg in new[] { "-nostdin", "-v", "error", "-ss", Seconds(startMs), "-i", media.Path,
                "-t", Seconds(endMs - startMs), "-map", "0:a:" + media.AudioOrdinal.ToString(CultureInfo.InvariantCulture),
                "-vn", "-sn", "-dn", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", "-map_metadata", "-1", "-y", temp })
                info.ArgumentList.Add(arg);
            using var process = Process.Start(info) ?? throw new IOException("FFmpeg failed to start.");
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(true);
                await process.WaitForExitAsync();
                return BadRequest("Audio preview timed out or was cancelled.");
            }
            await stderr;
            if (process.ExitCode != 0 || !media.FileMatches() || !System.IO.File.Exists(temp))
                return BadRequest("CleanFin could not extract audio from this track.");
            Response.Headers.CacheControl = "no-store";
            return File(await System.IO.File.ReadAllBytesAsync(temp, ct), "audio/wav");
        }
        catch (FormatException e) { return BadRequest(e.Message); }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception)
        { return BadRequest("Audio preview is unavailable."); }
        finally
        {
            try { System.IO.File.Delete(temp); }
            finally { PreviewGate.Release(); }
        }
    }

    public sealed class EditRequest {public int Revision{get;set;} public long StartMs{get;set;} public long EndMs{get;set;}}
    [HttpPut("{item:guid}/{index:int}")]
    public IActionResult Edit(Guid item,int index,[FromBody] EditRequest request)
    {
        try {
            var r=RecordEngine.Load(item);
            if(r.RecordRevision!=request.Revision)return Conflict("Record changed. Reload before editing.");
            if(index<0||index>=r.Events.Count)return NotFound();
            var original=JsonSerializer.Serialize(r,RecordEngine.Json);
            var e=r.Events[index];
            var lo=Math.Max(0,(e.OriginalCueStartMs??e.StartMs)-2000);
            var hi=(e.OriginalCueEndMs??e.EndMs)+2000;
            if(request.StartMs<lo||request.EndMs>hi||request.EndMs<=request.StartMs)return BadRequest("Invalid review interval.");
            e.OriginalCueStartMs??=e.StartMs;e.OriginalCueEndMs??=e.EndMs;
            e.StartMs=request.StartMs;e.EndMs=request.EndMs;e.TimingSource="manual-review";e.TimingPrecision="manual";
            r.RecordRevision=checked(r.RecordRevision+1);
            return RecordEngine.TryReplace(r,original)?Ok(r):Conflict("Record changed. Reload before editing.");
        }catch(IOException){return NotFound();}catch(FormatException ex){return BadRequest(ex.Message);}
    }
    [HttpGet("{item:guid}/{index:int}/audio")]
    public async Task<IActionResult> Audio(Guid item,int index,[FromQuery]int revision,[FromQuery]bool filtered,[FromQuery]long startMs,[FromQuery]long endMs,CancellationToken ct)
    {
        if(!await PreviewGate.WaitAsync(0,ct))return Conflict("Another preview is running.");
        var temp=Path.Combine(Path.GetTempPath(),"cleanfin-"+Guid.NewGuid().ToString("N")+".wav");
        try{
            var r=RecordEngine.Load(item);
            if(r.RecordRevision!=revision)return Conflict("Record changed.");
            if(index<0||index>=r.Events.Count)return NotFound();
            var e=r.Events[index];long lo=Math.Max(0,(e.OriginalCueStartMs??e.StartMs)-2000),hi=(e.OriginalCueEndMs??e.EndMs)+2000;
            if(hi-lo>30000||startMs<lo||endMs>hi||endMs<=startMs)return BadRequest("Invalid preview interval.");
            var media=library.GetItemById(item);
            if(media is null||r.MediaSourceId!=item||!System.IO.File.Exists(media.Path))return BadRequest("Preview requires primary local media.");
            var tracks=media.GetMediaStreams().Where(x=>x.Type==MediaStreamType.Audio).OrderBy(x=>x.Index).ToList();
            int ordinal=tracks.FindIndex(x=>x.Index==r.AudioStreamIndex);if(ordinal<0)return BadRequest("Audio track missing.");
            string Sec(long ms)=>(ms/1000m).ToString(CultureInfo.InvariantCulture);
            var psi=new ProcessStartInfo(encoder.EncoderPath){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true};
            foreach(var arg in new[]{"-nostdin","-v","error","-ss",Sec(lo),"-i",media.Path,"-t",Sec(hi-lo),"-map","0:a:"+ordinal,"-vn","-sn","-dn","-ac","1","-ar","16000","-c:a","pcm_s16le","-f","wav"})psi.ArgumentList.Add(arg);
            if(filtered){psi.ArgumentList.Add("-af");psi.ArgumentList.Add("volume=0:enable='between(t,"+Sec(startMs-lo)+","+Sec(endMs-lo)+")'");}
            psi.ArgumentList.Add("-y");psi.ArgumentList.Add(temp);
            using var process=Process.Start(psi)??throw new IOException("FFmpeg failed.");
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(25));
            var stderr=process.StandardError.ReadToEndAsync();
            try{await process.WaitForExitAsync(timeout.Token);}catch(OperationCanceledException){if(!process.HasExited)process.Kill(true);await process.WaitForExitAsync();return BadRequest("Preview cancelled or timed out.");}
            await stderr;
            if(process.ExitCode!=0||!System.IO.File.Exists(temp))return BadRequest("Audio extraction failed.");
            Response.Headers["Cache-Control"]="no-store";
            return Ok(new { audioBase64=Convert.ToBase64String(await System.IO.File.ReadAllBytesAsync(temp,ct)), contentType="audio/wav" });
        }catch(IOException){return BadRequest("Preview unavailable.");}catch(FormatException ex){return BadRequest(ex.Message);}
        finally{try{System.IO.File.Delete(temp);}finally{PreviewGate.Release();}}
    }
}