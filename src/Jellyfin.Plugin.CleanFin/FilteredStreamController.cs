using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.CleanFin;

[ApiController]
[AllowAnonymous]
[Route("CleanFin/Stream/{key}")]
public sealed class FilteredStreamController(FilteredStream streams, ILibraryManager library, IUserManager users) : ControllerBase
{
    [HttpGet("index.m3u8")]
    public IActionResult Playlist(string key)
    {
        var session = Find(key);
        return session is null ? NotFound() : Content(FilteredStream.Playlist(session), "application/vnd.apple.mpegurl");
    }

    [HttpGet("segment/{index:int}.ts")]
    public async Task<IActionResult> Segment(string key, int index, CancellationToken ct)
    {
        var session = Find(key);
        if (session is null || index < 0 || index >= session.Segments.Length) return NotFound();
        try { return File(await streams.Render(session, index, ct), "video/mp2t", enableRangeProcessing: true); }
        catch (Exception error) when (error is IOException or FormatException or System.ComponentModel.Win32Exception
            || error is OperationCanceledException && !ct.IsCancellationRequested)
        { return StatusCode(StatusCodes.Status503ServiceUnavailable); }
    }

    // Native HLS segment requests do not carry Jellyfin's authorization header. The
    // random URL grants access to only this filtered stream for a limited time.
    private FilteredStream.Session? Find(string key)
    {
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        var session = streams.Find(key);
        if (session is null || users.GetUserById(session.User) is not { } user
            || user.HasPermission(PermissionKind.IsDisabled) || !user.IsParentalScheduleAllowed()
            || !user.HasPermission(PermissionKind.EnableVideoPlaybackTranscoding)
            || !user.HasPermission(PermissionKind.EnableAudioPlaybackTranscoding)
            || library.GetItemById<BaseItem>(session.Item, user)?.GetPlayAccess(user) != PlayAccess.Full) return null;
        return session;
    }
}
