using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.CleanFin;

public sealed class MetadataSyncTask(ILibraryManager library, IServiceScopeFactory scopeFactory, ILogger<MetadataSyncTask> logger) : IScheduledTask
{
    public string Name => "Sync CleanFin metadata";
    public string Key => "CleanFinMetadataSync";
    public string Description => "Download filtering records for matching movie editions and audio tracks.";
    public string Category => "CleanFin";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() =>
        [new() { Type = TaskTriggerInfoType.StartupTrigger },
         new() { Type = TaskTriggerInfoType.IntervalTrigger, IntervalTicks = TimeSpan.FromDays(1).Ticks }];

    private sealed record Candidate(Uri Manifest, string Provider, CatalogEntry Entry);

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration;
        if (config?.AutomaticMetadataSync != true) return;

        var providers = await Task.WhenAll(MetadataRepository.Enabled(config)
            .Select(provider => LoadCatalog(provider, cancellationToken)));
        var records = providers.SelectMany(rows => rows).ToArray();
        if (records.Length == 0) return;
        var byTmdb = records.Where(row => row.Entry.TmdbId is not null).ToLookup(row => row.Entry.TmdbId, StringComparer.Ordinal);
        var byImdb = records.Where(row => row.Entry.ImdbId is not null).ToLookup(row => row.Entry.ImdbId, StringComparer.Ordinal);

        using var scope = scopeFactory.CreateScope();
        var media = scope.ServiceProvider.GetRequiredService<MediaSelections>();
        var items = library.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Movie], Recursive = true });
        for (var index = 0; index < items.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = items[index];
            var candidates = byTmdb[item.GetProviderId(MediaBrowser.Model.Entities.MetadataProvider.Tmdb)?.Trim()]
                .Union(byImdb[item.GetProviderId(MediaBrowser.Model.Entities.MetadataProvider.Imdb)?.Trim().ToLowerInvariant()]).ToArray();
            if (candidates.Length > 0)
            {
                try { await SyncItem(media, item.Id, candidates, cancellationToken); }
                catch (Exception ex) when (IsSyncError(ex, cancellationToken))
                {
                    logger.LogWarning(ex, "CleanFin could not sync records for movie {ItemId}", item.Id);
                }
            }
            progress.Report((index + 1d) / items.Count * 100);
        }
    }

    private async Task<Candidate[]> LoadCatalog(MetadataProvider provider, CancellationToken ct)
    {
        try
        {
            var uri = MetadataRepository.ManifestUri(provider.ManifestUrl);
            var catalog = await MetadataRepository.Catalog(uri, ct);
            return catalog.Records.Select(row => new Candidate(uri, provider.Name, row)).ToArray();
        }
        catch (Exception ex) when (IsSyncError(ex, ct))
        {
            logger.LogWarning(ex, "CleanFin could not sync provider {Provider}", provider.Name);
            return [];
        }
    }

    private async Task SyncItem(MediaSelections media, Guid item, Candidate[] rows, CancellationToken ct)
    {
        var sources = media.List(item);
        foreach (var source in sources)
        foreach (var track in source.Tracks)
        {
            ct.ThrowIfCancellationRequested();
            if (track.Language == "und" || source.Tracks.Count(t => t.Language == track.Language) != 1) continue;
            try
            {
                var previous = LocalRecordStore.Read(item, source.Id, track.Index);
                if (previous is { ProviderUrl: null }) continue;
                var selection = media.Resolve(item, source.Id, track.Index);
                var sameRuntimeVersions = sources.Count(version => version.RuntimeMs == source.RuntimeMs);
                var editions = MetadataRepository.MatchingEditions(selection, rows.Select(row => row.Entry), sameRuntimeVersions);
                var matches = rows.Where(row => editions.Contains(row.Entry)).ToArray();
                if (matches.Length == 0) continue;
                var provider = matches[0].Manifest;
                var match = matches.Where(row => row.Manifest == provider).MaxBy(row => row.Entry.Revision)!;
                if (matches.Count(row => row.Manifest == provider && row.Entry.Revision == match.Entry.Revision) != 1) continue;
                if (previous is not null && (previous.ProviderUrl != provider.AbsoluteUri
                    || !string.Equals(previous.Record.Edition, match.Entry.Edition, StringComparison.OrdinalIgnoreCase)
                    || selection.MatchesBinding(previous.Binding) && previous.Record.Revision >= match.Entry.Revision)) continue;

                var record = await MetadataRepository.Download(provider, match.Entry, selection, ct);
                if (!selection.FileMatches()) continue;
                var saved = new SavedRecord(Guid.NewGuid(), selection.Binding, $"Synced from {match.Provider}", true, record, provider.AbsoluteUri);
                LocalRecordStore.Write(item, source.Id, track.Index, previous?.Version, saved);
            }
            catch (Exception ex) when (IsSyncError(ex, ct))
            {
                logger.LogWarning(ex, "CleanFin could not sync source {SourceId}, audio {AudioIndex}", source.Id, track.Index);
            }
        }
    }

    private static bool IsSyncError(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or IOException or UnauthorizedAccessException or FormatException or System.Text.Json.JsonException
            || ex is OperationCanceledException && !ct.IsCancellationRequested;
}
