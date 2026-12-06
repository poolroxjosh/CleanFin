using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.CleanFin;

public sealed class MetadataProvider
{
    public string Name { get; set; } = "";
    public string ManifestUrl { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public sealed record CatalogEntry(
    string? TmdbId, string? ImdbId, string Edition, long RuntimeMs, string AudioLanguage, int Revision, string Path);

public sealed record ProviderCatalog(int SchemaVersion, CatalogEntry[] Records);
public sealed record ProviderResult(string Name, string ManifestUrl, CatalogEntry[] Matches, string? Error = null);

internal static class MetadataRepository
{
    public const string OfficialUrl = "https://raw.githubusercontent.com/poolroxjosh/CleanFin-Database/main/manifest.json";
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(12) };

    public static IEnumerable<MetadataProvider> Enabled(PluginConfiguration configuration)
    {
        if (configuration.OfficialProviderEnabled)
            yield return new MetadataProvider { Name = "CleanFin Official", ManifestUrl = OfficialUrl };
        foreach (var provider in (configuration.MetadataProviders ?? []).Where(p => p is not null && p.Enabled).Take(10))
            yield return provider;
    }

    public static Uri ManifestUri(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
            throw new FormatException("Enter an HTTPS URL that points directly to the JSON manifest.");
        return uri;
    }

    public static async Task<ProviderResult> Lookup(MetadataProvider provider, MediaSelection media, CancellationToken ct)
    {
        try
        {
            var catalog = await Catalog(ManifestUri(provider.ManifestUrl), ct);
            var matches = catalog.Records.Where(row => Matches(row, media))
                .OrderBy(row => row.Edition, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(row => row.Revision).Take(50).ToArray();
            return new ProviderResult(provider.Name, provider.ManifestUrl, matches);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or FormatException
            || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return new ProviderResult(provider.Name, provider.ManifestUrl, [], "The catalog could not be loaded. Check its URL and format.");
        }
    }

    public static async Task<PortableRecord> Download(MetadataProvider provider, string path, MediaSelection media, CancellationToken ct)
    {
        var manifest = ManifestUri(provider.ManifestUrl);
        var catalog = await Catalog(manifest, ct);
        var entry = catalog.Records.FirstOrDefault(row => row.Path == path && Matches(row, media))
            ?? throw new FormatException("This record is no longer listed as compatible.");
        return await Download(manifest, entry, media, ct);
    }

    internal static async Task<PortableRecord> Download(Uri manifest, CatalogEntry entry, MediaSelection media, CancellationToken ct)
    {
        var record = await Read<PortableRecord>(new Uri(manifest, entry.Path), 1_000_000, ct);
        record.Validate();
        if (!record.MatchesIdentity(media.Identity) || !record.MatchesTrack(media)
            || record.TmdbId != entry.TmdbId || record.ImdbId != entry.ImdbId
            || record.Edition != entry.Edition || record.RuntimeMs != entry.RuntimeMs
            || record.AudioLanguage != entry.AudioLanguage || record.Revision != entry.Revision)
            throw new FormatException("The downloaded record does not match its catalog entry or this track.");
        return record.RestoreRecordedWords();
    }

    private static bool Matches(CatalogEntry row, MediaSelection media) =>
        media.Identity.MatchesIds(row.TmdbId, row.ImdbId)
        && PortableRecord.NormalizeLanguage(row.AudioLanguage) == PortableRecord.NormalizeLanguage(media.Track.Language)
        && Math.Abs(row.RuntimeMs - media.Identity.RuntimeMs) <= PortableRecord.RuntimeToleranceMs;

    internal static CatalogEntry[] MatchingEditions(MediaSelection media, IEnumerable<CatalogEntry> rows, int sameRuntimeVersions)
    {
        var exact = rows.Where(row => row.RuntimeMs == media.Identity.RuntimeMs
            && media.Identity.MatchesIds(row.TmdbId, row.ImdbId)
            && PortableRecord.NormalizeLanguage(row.AudioLanguage) == media.Track.Language).ToArray();
        var filename = Path.GetFileNameWithoutExtension(media.Path);
        var separator = filename.LastIndexOf(" - ", StringComparison.Ordinal);
        var versionName = separator < 0 ? null : filename[(separator + 3)..].Trim();
        var named = exact.Where(row => string.Equals(row.Edition.Trim(), versionName, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (named.Length > 0) return named;

        var hasEditionMarker = versionName is not null && Regex.IsMatch(versionName,
            @"\b(?:cut|edition|extended|theatrical|unrated|restored|remastered)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return !hasEditionMarker && sameRuntimeVersions == 1
            && exact.Select(row => row.Edition.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 ? exact : [];
    }

    internal static async Task<ProviderCatalog> Catalog(Uri manifest, CancellationToken ct)
    {
        var catalog = await Read<ProviderCatalog>(manifest, 4_000_000, ct);
        if (catalog.SchemaVersion != 1 || catalog.Records is null || catalog.Records.Any(row => row is null
            || row.RuntimeMs is <= 0 or > PortableRecord.MaxRuntimeMs || row.Revision is < 1 or int.MaxValue
            || string.IsNullOrWhiteSpace(row.Edition) || row.Edition.Length > 120 || !PortableRecord.ValidLanguage(row.AudioLanguage)
            || (row.TmdbId is null && row.ImdbId is null)
            || !PortableRecord.ValidTmdbId(row.TmdbId) || !PortableRecord.ValidImdbId(row.ImdbId)
            || row.Path is null || !Regex.IsMatch(row.Path, @"^(?:[A-Za-z0-9_-]+/)*[A-Za-z0-9_-]+\.json\z"))
            || catalog.Records.Select(row => row.Path).Distinct(StringComparer.Ordinal).Count() != catalog.Records.Length)
            throw new FormatException("Invalid provider catalog.");
        return catalog;
    }

    private static async Task<T> Read<T>(Uri uri, int limit, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > limit) throw new FormatException("Repository file is too large.");
        await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
        using var buffer = new MemoryStream();
        var chunk = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(chunk, deadline.Token)) != 0)
        {
            if (buffer.Length + read > limit) throw new FormatException("Repository file is too large.");
            buffer.Write(chunk, 0, read);
        }
        buffer.Position = 0;
        return await JsonSerializer.DeserializeAsync<T>(buffer, RecordEngine.Json, deadline.Token)
            ?? throw new FormatException("Repository file was empty.");
    }
}
