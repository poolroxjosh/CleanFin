using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.CleanFin;

[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("CleanFin/Playback")]
public sealed class FilteredPlaybackController(MediaSelections media, FilteredPlayback playback) : ControllerBase
{
    private const string PlaybackCookie = "cleanfin-playback";

    private static JsonResult Json(object value) => new(value, RecordEngine.Json);

    public sealed record StartRequest(Guid Version, string[] Categories);
    public sealed record PreviewRequest(long StartMs, long EndMs, FilterRange? Event);

    [HttpPost("{item:guid}/{source:guid}/{audio:int}")]
    [RequestSizeLimit(100_000)]
    public IActionResult Start(Guid item, Guid source, int audio, StartRequest request)
    {
        try
        {
            var selection = media.Resolve(item, source, audio);
            var saved = LocalRecordStore.Read(item, source, audio);
            if (saved is null || saved.Version != request.Version || !saved.Verified || saved.Binding != selection.Binding
                || !saved.Record.MatchesTrack(selection))
                return Conflict("Save a verified record for this exact edition and audio track before preparing playback.");
            var categories = saved.Record.Events.Select(e => e.Category).ToHashSet(StringComparer.Ordinal);
            if (request.Categories is null || request.Categories.Length > categories.Count || request.Categories.Any(c => !categories.Contains(c)))
                return BadRequest("Choose categories from the current record.");
            return Json(StatusOf(playback.Start(selection, item, saved, request.Categories)));
        }
        catch (FormatException e) { return BadRequest(e.Message); }
    }

    [HttpPost("{item:guid}/{source:guid}/{audio:int}/preview")]
    [RequestSizeLimit(4_000)]
    public async Task<IActionResult> Preview(Guid item, Guid source, int audio, PreviewRequest request, CancellationToken ct)
    {
        try
        {
            var selection = media.Resolve(item, source, audio);
            if (request.StartMs < 0 || request.EndMs > selection.Identity.RuntimeMs
                || request.EndMs <= request.StartMs || request.EndMs - request.StartMs > 30_000)
                return BadRequest("Choose a preview range of up to 30 seconds.");
            if (request.Event is { } range && (range.Action is not ("skip" or "mute")
                || range.StartMs < 0 || range.EndMs <= range.StartMs || range.EndMs > selection.Identity.RuntimeMs))
                return BadRequest("Check the event start, end and action.");
            var plan = RenderPlan.Create(request.Event is null ? [] : [request.Event], request.StartMs, request.EndMs);
            var stream = await playback.Preview(selection, plan, request.StartMs, ct);
            Response.Headers.CacheControl = "no-store";
            return File(stream, "video/mp4");
        }
        catch (FormatException e) { return BadRequest(e.Message); }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or OperationCanceledException)
        { return BadRequest("CleanFin could not render this preview."); }
    }

    [HttpGet("jobs/{id:guid}")]
    public IActionResult Status(Guid id) => playback.Find(id) is { } job ? Json(StatusOf(job)) : NotFound();

    [HttpDelete("jobs/{id:guid}")]
    public IActionResult Cancel(Guid id)
    {
        if (playback.Find(id) is not { State: "preparing" } job) return NotFound();
        job.Cancellation.Cancel();
        return NoContent();
    }

    // A short-lived cookie scoped to the finished video lets the browser make range requests.
    [AllowAnonymous]
    [HttpGet("media/{id:guid}")]
    [HttpHead("media/{id:guid}")]
    public IActionResult Media(Guid id)
    {
        if (playback.Find(id) is not { State: "ready" } job
            || !Request.Cookies.TryGetValue(PlaybackCookie, out var token)
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(job.PlaybackToken)))
            return NotFound();
        try
        {
            var file = new FileStream(job.Output, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                65536, FileOptions.Asynchronous);
            Response.Headers.CacheControl = "private, no-store";
            Response.Headers["Referrer-Policy"] = "no-referrer";
            return File(file, "video/mp4", enableRangeProcessing: true);
        }
        catch (FileNotFoundException) { return NotFound(); }
    }

    private object StatusOf(FilteredPlayback.Job job)
    {
        Response.Headers.CacheControl = "no-store";
        var state = job.State;
        if (state == "ready")
        {
            Response.Cookies.Append(PlaybackCookie, job.PlaybackToken, new CookieOptions
            {
                HttpOnly = true,
                Secure = Request.IsHttps,
                SameSite = SameSiteMode.Strict,
                Path = Request.PathBase + "/CleanFin/Playback/media/" + job.Id,
                Expires = job.Expires
            });
        }

        return new
        {
            job.Id,
            state,
            progress = Math.Clamp((double)Interlocked.Read(ref job.RenderedMs) / job.Duration, 0, 1),
            durationMs = job.Duration
        };
    }
}
