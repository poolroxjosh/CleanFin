using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace Jellyfin.Plugin.CleanFin;
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("CleanFin/Records")]
public sealed class RecordsController : ControllerBase
{
    public sealed class ScanRequest
    {
        public Guid MediaSourceId { get; set; }
        public int AudioStreamIndex { get; set; }
        public string SubtitleText { get; set; } = "";
    }
    [HttpPost("{item:guid}/scan")]
    public IActionResult Scan(Guid item,[FromBody] ScanRequest request)
    {
        try
        {
            var record=new FilteringRecord{ItemId=item,MediaSourceId=request.MediaSourceId,AudioStreamIndex=request.AudioStreamIndex,DictionaryVersion=RecordEngine.DictionaryVersion,AnalyzerVersion="subtitle-1",Events=SubtitleScanner.Scan(request.SubtitleText,RecordEngine.Words)};
            try { record.RecordRevision=checked(RecordEngine.Load(item).RecordRevision+1); } catch(FileNotFoundException) {} catch(DirectoryNotFoundException) {}
            RecordEngine.Save(record,true);
            return Ok(record);
        }
        catch(FormatException ex){return BadRequest(ex.Message);}
    }
    [HttpGet("{item:guid}")]
    public IActionResult Get(Guid item)
    {
        try { return Ok(RecordEngine.Load(item)); }
        catch (FileNotFoundException) { return NotFound(); }
        catch (DirectoryNotFoundException) { return NotFound(); }
        catch (Exception) { return BadRequest("Invalid local record."); }
    }
    [HttpPut("{item:guid}")]
    public IActionResult Put(Guid item, [FromBody] FilteringRecord record)
    {
        if (record.ItemId != item) return BadRequest("Item mismatch.");
        try { RecordEngine.Save(record); return Ok(record); }
        catch (FormatException ex) { return BadRequest(ex.Message); }
    }
}
