using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.CleanFin;

[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("CleanFin/Library")]
public sealed class LibraryController(MediaSelections media) : ControllerBase
{
    private static JsonResult Json(object value) => new(value, RecordEngine.Json);

    public sealed record SaveRequest(Guid? ExpectedVersion, bool Verified, PortableRecord Record);
    public sealed record DownloadRequest(string ManifestUrl, string Path);

    [HttpGet("{item:guid}/sources")]
    public IActionResult Sources(Guid item)
    {
        try { return Json(media.List(item)); }
        catch (FormatException e) { return BadRequest(e.Message); }
    }

    [HttpGet("{item:guid}/{source:guid}/{audio:int}")]
    public IActionResult Get(Guid item, Guid source, int audio)
    {
        try
        {
            var selection = media.Resolve(item, source, audio);
            var stored = LocalRecordStore.Read(item, source, audio);
            var draft = stored is null ? LegacyDraft(item, source, audio, selection) : null;
            var starter = new PortableRecord(1, 1, selection.Identity.Title, selection.Identity.TmdbId, selection.Identity.ImdbId,
                "", selection.Identity.RuntimeMs, selection.Track.Language, []);
            return Json(new { starter, stored, draft, bindingMatches = stored?.Binding == selection.Binding });
        }
        catch (FormatException e) { return BadRequest(e.Message); }
    }

    [HttpPut("{item:guid}/{source:guid}/{audio:int}")]
    [RequestSizeLimit(1_000_000)]
    public IActionResult Save(Guid item, Guid source, int audio, SaveRequest request)
    {
        try
        {
            var selection = media.Resolve(item, source, audio);
            request.Record.Validate();
            if (!request.Record.MatchesTrack(selection))
                return BadRequest("The timestamps, runtime or audio language do not match the selected media.");
            if ((request.Record.TmdbId is not null && selection.Identity.TmdbId is not null && request.Record.TmdbId != selection.Identity.TmdbId)
                || (request.Record.ImdbId is not null && selection.Identity.ImdbId is not null && request.Record.ImdbId != selection.Identity.ImdbId))
                return BadRequest("The record identifies different media.");

            var previous = LocalRecordStore.Read(item, source, audio);
            if (previous?.Record.Revision == int.MaxValue - 1)
                return Conflict("The local record revision cannot be incremented.");
            var revision = Math.Max(request.Record.Revision, previous is null ? 1 : previous.Record.Revision + 1);
            var record = request.Record with
            {
                Revision = revision,
                Events = request.Record.Events.OrderBy(e => e.StartMs).ThenBy(e => e.EndMs).ToArray()
            };
            var saved = new SavedRecord(Guid.NewGuid(), selection.Binding, request.Verified ? "Locally verified" : "Local draft", request.Verified, record);
            var result = LocalRecordStore.Write(item, source, audio, request.ExpectedVersion, saved);
            return result is null ? Conflict("This record changed. Reload the track before saving again.") : Json(result);
        }
        catch (FormatException e) { return BadRequest(e.Message); }
    }

    [HttpGet("{item:guid}/{source:guid}/{audio:int}/providers")]
    public async Task<IActionResult> Providers(Guid item, Guid source, int audio, CancellationToken ct)
    {
        try
        {
            var selection = media.Resolve(item, source, audio);
            if (selection.Identity.TmdbId is null && selection.Identity.ImdbId is null)
                return BadRequest("Add a TMDB or IMDb ID in Jellyfin to find database records.");
            return Json(await Task.WhenAll(MetadataRepository.Enabled(Plugin.Instance!.Configuration)
                .Select(p => MetadataRepository.Lookup(p, selection, ct))));
        }
        catch (FormatException e) { return BadRequest(e.Message); }
    }

    [HttpPost("{item:guid}/{source:guid}/{audio:int}/providers")]
    public async Task<IActionResult> Download(Guid item, Guid source, int audio, DownloadRequest request, CancellationToken ct)
    {
        try
        {
            var selection = media.Resolve(item, source, audio);
            var provider = MetadataRepository.Enabled(Plugin.Instance!.Configuration)
                .FirstOrDefault(p => p.ManifestUrl == request.ManifestUrl)
                ?? throw new FormatException("Enable this provider in settings first.");
            return Json(await MetadataRepository.Download(provider, request.Path, selection, ct));
        }
        catch (FormatException e) { return BadRequest(e.Message); }
        catch (Exception e) when (e is HttpRequestException or IOException or System.Text.Json.JsonException
            || e is OperationCanceledException && !ct.IsCancellationRequested)
        { return BadRequest("The record could not be downloaded. Check the provider and try again."); }
    }

    private static PortableRecord? LegacyDraft(Guid item, Guid source, int audio, MediaSelection selection)
    {
        try
        {
            var old = RecordEngine.Load(item);
            if (old.MediaSourceId != source || old.AudioStreamIndex != audio) return null;
            return new PortableRecord(1, old.RecordRevision, selection.Identity.Title, selection.Identity.TmdbId,
                selection.Identity.ImdbId, "Unknown edition", selection.Identity.RuntimeMs, selection.Track.Language,
                old.Events.Where(e => e.EndMs <= selection.Identity.RuntimeMs)
                    .Select(e => new FilterRange(e.StartMs, e.EndMs, "mute", e.ContentId)).ToArray());
        }
        catch (Exception e) when (e is IOException or FormatException or System.Text.Json.JsonException) { return null; }
    }
}
