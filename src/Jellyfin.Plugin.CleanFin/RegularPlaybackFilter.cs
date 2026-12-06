using Jellyfin.Data.Enums;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Library;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CleanFin;

public sealed class RegularPlaybackFilter(
    MediaSelections media, FilteredStream streams, ILibraryManager library, IUserManager users,
    ILogger<RegularPlaybackFilter> logger) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var request = context.HttpContext.Request;
        if (request.Headers["X-CleanFin-Playback"] != "filter"
            || request.Path.Value?.EndsWith("/PlaybackInfo", StringComparison.OrdinalIgnoreCase) != true
            || !UserPreferencesController.TryGetAccount(context.HttpContext.User, out var account)
            || !Guid.TryParse(context.RouteData.Values["itemId"]?.ToString(), out var itemId))
        {
            await next();
            return;
        }

        context.ActionArguments.TryGetValue("playbackInfoDto", out var dto);
        var explicitAudio = (int?) ((context.ActionArguments.TryGetValue("audioStreamIndex", out var index) ? index : null)
            ?? dto?.GetType().GetProperty("AudioStreamIndex")?.GetValue(dto));
        var result = await next();
        if (result.Result is not ObjectResult { Value: PlaybackInfoResponse reply }) return;
        var user = users.GetUserById(account);
        var item = user is null ? null : library.GetItemById<BaseItem>(itemId, user);
        if (user is null || item is null || item.MediaType != Jellyfin.Data.Enums.MediaType.Video) return;

        var response = context.HttpContext.Response;
        response.Headers.CacheControl = "private, no-store";
        void Unavailable()
        {
            response.Headers["X-CleanFin-Status"] = "unavailable";
            reply.MediaSources = [];
        }

        try
        {
            var preferences = WordPreferences.Read(account);
            if (!preferences.Enabled) return;
            var source = reply.MediaSources.FirstOrDefault(s => s.SupportsDirectPlay)
                ?? reply.MediaSources.FirstOrDefault(s => s.SupportsDirectStream)
                ?? reply.MediaSources.FirstOrDefault(s => s.SupportsTranscoding);
            if (source is null || !Guid.TryParse(source.Id, out var sourceId))
            {
                Unavailable();
                return;
            }

            var audio = explicitAudio is >= 0 ? explicitAudio
                : source.DefaultAudioStreamIndex ?? source.MediaStreams.FirstOrDefault(s => s.Type == MediaStreamType.Audio)?.Index;
            if (audio is null || item.GetPlayAccess(user) != PlayAccess.Full)
            {
                Unavailable();
                return;
            }

            var selection = media.Resolve(itemId, sourceId, audio.Value);
            var saved = LocalRecordStore.Read(itemId, sourceId, audio.Value);
            if (saved is not { Verified: true } || !selection.MatchesBinding(saved.Binding)
                || !saved.Record.MatchesTrack(selection))
            {
                Unavailable();
                return;
            }

            var events = saved.Record.Events.Where(range => WordPreferences.Includes(preferences, range)).ToArray();
            reply.MediaSources = [source];
            if (events.Length == 0) return;
            if (!user.HasPermission(PermissionKind.EnableVideoPlaybackTranscoding)
                || !user.HasPermission(PermissionKind.EnableAudioPlaybackTranscoding))
            {
                Unavailable();
                return;
            }

            var plan = RenderPlan.Create(events, 0, selection.Identity.RuntimeMs);
            var session = streams.Start(account, itemId, selection, plan);
            source.SupportsDirectPlay = false;
            source.SupportsDirectStream = false;
            source.SupportsTranscoding = true;
            source.TranscodingSubProtocol = MediaStreamProtocol.hls;
            source.TranscodingContainer = "ts";
            source.TranscodingUrl = $"CleanFin/Stream/{session.Key}/index.m3u8?PlaySessionId={reply.PlaySessionId}";
            source.RunTimeTicks = plan.DurationMs * TimeSpan.TicksPerMillisecond;
            source.DefaultAudioStreamIndex = audio;
            source.DefaultSubtitleStreamIndex = null;
            source.MediaStreams = source.MediaStreams.Where(s => s.Type == MediaStreamType.Video
                || s.Type == MediaStreamType.Audio && s.Index == audio).ToArray();
            response.Headers["X-CleanFin-Status"] = "filtered";
        }
        catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            logger.LogDebug(error, "CleanFin cannot filter video {ItemId}", itemId);
            Unavailable();
        }
    }
}
