using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace Jellyfin.Plugin.CleanFin;
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("CleanFin/Records")]
public sealed class RecordsController : ControllerBase
{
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
