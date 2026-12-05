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
            sourceId = Normalize(context.HttpContext.Request.Query["MediaSourceId"].ToString());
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
        if (config?.AudioProbeEnabled == true && Guid.TryParse(config.TestUserId, out var targetUser) && targetUser != Guid.Empty && Guid.TryParse(userId, out var actualUser) && actualUser == targetUser && Guid.TryParse(config.TestItemId, out var targetItem) && targetItem != Guid.Empty && Guid.TryParse(itemId, out var actualItem) && actualItem == targetItem)
        {
            if (path.EndsWith("/PlaybackInfo", StringComparison.OrdinalIgnoreCase) && context.ActionArguments.ContainsKey("allowAudioStreamCopy") && context.ActionArguments.ContainsKey("enableDirectPlay"))
            {
                context.ActionArguments["allowAudioStreamCopy"] = false;
                context.ActionArguments["enableDirectPlay"] = false;
                logger.LogInformation("CleanFin audio probe: disabled direct play and audio copy for negotiation; video options unchanged; NO MUTING");
            }
            else if (string.Equals(controller, "DynamicHls", StringComparison.OrdinalIgnoreCase) && context.ActionArguments.ContainsKey("allowAudioStreamCopy"))
            {
                context.ActionArguments["allowAudioStreamCopy"] = false;
                logger.LogInformation("CleanFin audio probe: disabled audio copy for HLS; video options unchanged; NO MUTING");
            }
        }
        var result = await next();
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
