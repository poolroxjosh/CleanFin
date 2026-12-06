using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.CleanFin;

[ApiController]
[Authorize]
[Route("CleanFin")]
public sealed class UserPreferencesController : ControllerBase
{
    internal static bool TryGetAccount(ClaimsPrincipal principal, out Guid user) =>
        Guid.TryParse(principal.FindFirstValue("Jellyfin-UserId"), out user) && user != Guid.Empty;

    [HttpGet("Preferences")]
    public IActionResult Get()
    {
        if (!TryGetAccount(User, out var user)) return Forbid();
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(new
        {
            preferences = WordPreferences.Read(user),
            words = WordPreferences.DisplayWords().Select(word => new { word.Id, word.Label, word.Group })
        }, RecordEngine.Json);
    }

    [Authorize(Policy = "RequiresElevation")]
    [HttpGet("Preferences/word-labels")]
    public IActionResult GetWordLabels()
    {
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(WordPreferences.DisplayWords(), RecordEngine.Json);
    }

    [HttpPut("Preferences")]
    [RequestSizeLimit(4_000)]
    public IActionResult Put(UserFilterPreferences preferences)
    {
        if (!TryGetAccount(User, out var user)) return Forbid();
        try
        {
            WordPreferences.Write(user, preferences);
            return NoContent();
        }
        catch (FormatException e) { return BadRequest(e.Message); }
    }

    [AllowAnonymous]
    [HttpGet("Web/client.js")]
    public IActionResult Script()
    {
        var resource = typeof(Plugin).Assembly.GetManifestResourceStream("Jellyfin.Plugin.CleanFin.Configuration.client.js");
        if (resource is null) return NotFound();
        Response.Headers.CacheControl = "no-cache";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(resource, "text/javascript; charset=utf-8");
    }
}
