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
        var result = await next();
        if (!enabled || !playback) return;
        try
        {
            var user = context.HttpContext.User;
            var userId = user.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? user.FindFirst("UserId")?.Value ?? "unknown";
            var itemId = route.TryGetValue("itemId", out var item) ? item?.ToString() : null;
            if (itemId is null && context.ActionArguments.TryGetValue("itemId", out var arg)) itemId = arg?.ToString();
            var sourceId = context.HttpContext.Request.Query["MediaSourceId"].ToString();
            logger.LogInformation("CleanFin playback: controller={Controller} action={Action} user={UserId} item={ItemId} source={SourceId} status={Status}", controller, action, userId, itemId, sourceId, context.HttpContext.Response.StatusCode);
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
