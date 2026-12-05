using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System.Security.Claims;
using System.Text.Json;
namespace Jellyfin.Plugin.CleanFin;
public sealed class PlaybackDiagnosticsFilter(ILogger<PlaybackDiagnosticsFilter> logger) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var enabled = Plugin.Instance?.Configuration.DiagnosticsEnabled == true;
        var route = context.RouteData.Values;
        var action = route.TryGetValue("action", out var a) ? a?.ToString() : null;
        var controller = route.TryGetValue("controller", out var c) ? c?.ToString() : null;
        var path = context.HttpContext.Request.Path.Value ?? "";
        var playback = path.EndsWith("/PlaybackInfo", StringComparison.OrdinalIgnoreCase)
            || string.Equals(controller, "Playstate", StringComparison.OrdinalIgnoreCase)
            || string.Equals(controller, "Videos", StringComparison.OrdinalIgnoreCase)
            || string.Equals(controller, "DynamicHls", StringComparison.OrdinalIgnoreCase);
        if ((!enabled && Plugin.Instance?.Configuration.AudioProbeEnabled != true) || !playback) { await next(); return; }
        string userId = "unknown", itemId = "unknown", sourceId = "unknown";
        var user = context.HttpContext.User;
        try
        {
            var claim = user.Claims.FirstOrDefault(c => c.Type.Equals("Jellyfin-UserId", StringComparison.OrdinalIgnoreCase));
            if (user.Identity?.IsAuthenticated == true && Guid.TryParse(claim?.Value, out var id) && id != Guid.Empty) userId = id.ToString("D");
            string Normalize(object? value) => Guid.TryParse(value?.ToString(), out var parsed) && parsed != Guid.Empty ? parsed.ToString("D") : "unknown";
            itemId = Normalize(route.TryGetValue("itemId", out var item) ? item : null);
            if (itemId == "unknown" && context.ActionArguments.TryGetValue("itemId", out var arg)) itemId = Normalize(arg);
            sourceId = Normalize(context.ActionArguments.TryGetValue("mediaSourceId", out var boundSource) ? boundSource : null);
            if (sourceId == "unknown") sourceId = Normalize(context.HttpContext.Request.Query["MediaSourceId"].ToString());
            foreach (var argValue in context.ActionArguments.Values)
            {
                if (argValue is null) continue;
                var type = argValue.GetType();
                if (itemId == "unknown") itemId = Normalize(type.GetProperty("ItemId")?.GetValue(argValue));
                if (sourceId == "unknown") sourceId = Normalize(type.GetProperty("MediaSourceId")?.GetValue(argValue));
            }
            if (userId == "unknown") logger.LogInformation("CleanFin identity unresolved: authenticated={Authenticated} jellyfinUserClaimPresent={ClaimPresent}", user.Identity?.IsAuthenticated == true, claim is not null);
            if (path.EndsWith("/PlaybackInfo", StringComparison.OrdinalIgnoreCase)) logger.LogInformation("CleanFin before negotiation: user={UserId} item={ItemId}", userId, itemId);
        }
        catch (Exception ex) { logger.LogWarning("CleanFin request diagnostics failed: {ErrorType}", ex.GetType().Name); }
        var config = Plugin.Instance?.Configuration;
        var userValid = Guid.TryParse(config?.TestUserId, out var targetUser) && targetUser != Guid.Empty;
        var itemValid = Guid.TryParse(config?.TestItemId, out var targetItem) && targetItem != Guid.Empty;
        var userMatch = userValid && Guid.TryParse(userId, out var actualUser) && actualUser == targetUser;
        var itemMatch = itemValid && Guid.TryParse(itemId, out var actualItem) && actualItem == targetItem;
        var negotiation = path.EndsWith("/PlaybackInfo", StringComparison.OrdinalIgnoreCase);
        var hls = string.Equals(controller, "DynamicHls", StringComparison.OrdinalIgnoreCase);
        if ((negotiation || hls) && (enabled || config?.AudioProbeEnabled == true))
        {
            logger.LogInformation("CleanFin probe decision: action={Action} enabled={Enabled} userValid={UserValid} itemValid={ItemValid} userMatch={UserMatch} itemMatch={ItemMatch} arguments={Arguments}", action, config?.AudioProbeEnabled, userValid, itemValid, userMatch, itemMatch, string.Join(",", context.ActionArguments.Keys));
        }
        string? recordIntervals = null;
        if (config?.UseLocalRecord == true && config.AudioProbeEnabled && config.MuteEnabled && userMatch && itemMatch && (negotiation || hls))
        {
            try
            {
                var record = RecordEngine.Load(targetItem);
                recordIntervals = RecordEngine.Intervals(record,config.PaddingBeforeMs,config.PaddingAfterMs);
                if (hls)
                {
                    context.ActionArguments.TryGetValue("audioStreamIndex", out var index);
                    var trackKnown = int.TryParse(index?.ToString(), out var track);
                    if (!trackKnown) trackKnown = int.TryParse(context.HttpContext.Request.Query["AudioStreamIndex"].ToString(), out track);
                    if (!Guid.TryParse(sourceId,out var source) || source != record.MediaSourceId || !trackKnown || track != record.AudioStreamIndex)
                    {
                        logger.LogWarning("CleanFin record mismatch: expectedSource={ExpectedSource} actualSource={ActualSource} expectedTrack={ExpectedTrack} actualTrack={ActualTrack} action={Action}", record.MediaSourceId, sourceId, record.AudioStreamIndex, trackKnown ? track.ToString() : "missing", action);
                        throw new FormatException("Media source or audio track does not match local record.");
                    }
                }
            }
            catch (Exception ex) { logger.LogWarning("CleanFin local record rejected: {Reason}",ex is FormatException ? ex.Message : ex.GetType().Name); context.Result = new StatusCodeResult(409); return; }
        }
        var hasEvents = recordIntervals is null || recordIntervals.Length > 0;
        if (config?.AudioProbeEnabled == true && userMatch && itemMatch && hasEvents && (negotiation || hls))
        {
            // Optional MVC parameters may be absent from ActionArguments even when declared.
            var parameters = context.ActionDescriptor.Parameters;
            bool SetFlag(string name, bool value)
            {
                var parameter = parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
                if (parameter is null || (parameter.ParameterType != typeof(bool) && parameter.ParameterType != typeof(bool?))) return false;
                context.ActionArguments.TryGetValue(parameter.Name, out var previous);
                context.ActionArguments[parameter.Name] = value;
                logger.LogInformation("CleanFin audio probe: {Parameter} before={Before} after={After}; negotiation flag only", parameter.Name, previous, value);
                return true;
            }
            var audioChanged = SetFlag("allowAudioStreamCopy", false);
            var directChanged = negotiation && SetFlag("enableDirectPlay", false);
            logger.LogInformation("CleanFin audio probe result: audioArgument={AudioArgument} directPlayArgument={DirectArgument}; declaredParameters={Parameters}", audioChanged, directChanged, string.Join(",", parameters.Select(p => p.Name)));
        }
        string? muteFilter = null;
        if (config?.MuteEnabled == true && config.AudioProbeEnabled && userMatch && itemMatch && hasEvents && hls)
        {
            try
            {
                if (!MuteTranscodeProxy.Registered) throw new InvalidOperationException("Transcode service was not available for decoration.");
                if (context.ActionArguments.TryGetValue("params", out var packed) && !string.IsNullOrEmpty(packed?.ToString())) throw new InvalidOperationException("Packed parameters are unsupported.");
                muteFilter = MuteTranscodeProxy.BuildFilter(recordIntervals ?? config.MuteIntervals);
                if (!context.ActionArguments.TryGetValue("playSessionId", out var session) || string.IsNullOrWhiteSpace(session?.ToString())) throw new InvalidOperationException("Missing playback session.");
                var original = session!.ToString()!;
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(userId + "|" + itemId + "|" + muteFilter))).ToLowerInvariant()[..24];
                var prefix = "cf-" + hash + "-";
                if (original.StartsWith("cf-", StringComparison.Ordinal) && !original.StartsWith(prefix, StringComparison.Ordinal)) throw new InvalidOperationException("Stale filtered session.");
                context.ActionArguments["playSessionId"] = original.StartsWith(prefix, StringComparison.Ordinal) ? original : prefix + original;
                if (enabled && (action?.Contains("Playlist", StringComparison.OrdinalIgnoreCase) == true)) logger.LogInformation("CleanFin mute experiment: isolated HLS session; filter={Filter}", muteFilter);
            }
            catch (Exception ex)
            {
                logger.LogWarning("CleanFin mute experiment rejected: {Reason}", ex.Message);
                context.Result = new StatusCodeResult(409);
                return;
            }
        }
        else if (hls && context.ActionArguments.TryGetValue("playSessionId", out var supplied) && supplied?.ToString()?.StartsWith("cf-", StringComparison.Ordinal) == true)
        {
            context.Result = new StatusCodeResult(409);
            return;
        }
        var previousFilter = MuteTranscodeProxy.ActiveFilter.Value;
        ActionExecutedContext result;
        try { MuteTranscodeProxy.ActiveFilter.Value = muteFilter; result = await next(); }
        finally { MuteTranscodeProxy.ActiveFilter.Value = previousFilter; }
        if (!enabled) return;
        try
        {
            logger.LogInformation("CleanFin playback: controller={Controller} action={Action} user={UserId} item={ItemId} source={SourceId} status={Status}", controller, action, userId, itemId, sourceId, (result.Result as ObjectResult)?.StatusCode ?? context.HttpContext.Response.StatusCode);
            if (path.EndsWith("/PlaybackInfo", StringComparison.OrdinalIgnoreCase) && result.Result is ObjectResult obj && obj.Value is not null)
            {
                using var json = JsonDocument.Parse(JsonSerializer.Serialize(obj.Value));
                if (json.RootElement.TryGetProperty("MediaSources", out var sources) && sources.ValueKind == JsonValueKind.Array)
                    foreach (var source in sources.EnumerateArray())
                    {
                        string Read(string key) => source.TryGetProperty(key, out var value) ? value.ToString() : "unknown";
                        logger.LogInformation("CleanFin negotiation: source={SourceId} directPlay={DirectPlay} directStream={DirectStream} transcode={Transcode}", Read("Id"), Read("SupportsDirectPlay"), Read("SupportsDirectStream"), Read("SupportsTranscoding"));
                    }
            }
        }
        catch (Exception ex) { logger.LogDebug("CleanFin diagnostics failed: {ErrorType}", ex.GetType().Name); }
    }
}
