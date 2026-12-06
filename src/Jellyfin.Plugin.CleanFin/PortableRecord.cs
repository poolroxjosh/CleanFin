using System.Globalization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.CleanFin;

public sealed record FilterRange(long StartMs, long EndMs, string Action, string Category, string? Label = null);

public sealed record PortableRecord(
    int SchemaVersion,
    int Revision,
    string Title,
    string? TmdbId,
    string? ImdbId,
    string Edition,
    long RuntimeMs,
    string AudioLanguage,
    FilterRange[] Events,
    bool CoverageReviewed = false)
{
    public const int MaxEvents = 1000;
    public const long MaxRuntimeMs = 86_400_000;
    public const long RuntimeToleranceMs = 1_000;

    internal void Validate()
    {
        if (SchemaVersion != 1 || Revision is < 1 or int.MaxValue || string.IsNullOrWhiteSpace(Title) || Title.Length > 300
            || string.IsNullOrWhiteSpace(Edition) || Edition.Length > 120 || !ValidLanguage(AudioLanguage)
            || RuntimeMs is <= 0 or > MaxRuntimeMs || Events is null || Events.Length > MaxEvents
            || !ValidTmdbId(TmdbId) || !ValidImdbId(ImdbId))
        {
            throw new FormatException("Check the record title, edition, identifiers, language, runtime, revision, and event count.");
        }

        foreach (var range in Events)
        {
            if (range is null || range.StartMs < 0 || range.EndMs <= range.StartMs || range.EndMs > RuntimeMs
                || range.Action is not ("mute" or "skip")
                || range.Category is null || !Regex.IsMatch(range.Category, @"^[a-z][a-z0-9.-]{0,63}\z")
                || range.Label?.Length > 160)
            {
                throw new FormatException("Every event needs a valid time range within the runtime, an action, and a category.");
            }
        }
    }

    internal bool MatchesIdentity(MediaIdentity identity) => identity.MatchesIds(TmdbId, ImdbId);

    internal bool MatchesTrack(MediaSelection media) =>
        Math.Abs(RuntimeMs - media.Identity.RuntimeMs) <= RuntimeToleranceMs
        && NormalizeLanguage(AudioLanguage) == media.Track.Language
        && Events.All(e => e.EndMs <= media.Identity.RuntimeMs);

    internal static bool ValidTmdbId(string? value) =>
        value is null || Regex.IsMatch(value, @"^[0-9]{1,12}\z");

    internal static bool ValidImdbId(string? value) =>
        value is null || Regex.IsMatch(value, @"^tt[0-9]{1,15}\z");

    internal static bool ValidLanguage(string? value) =>
        value is not null && Regex.IsMatch(value, @"^[a-z]{2,8}(?:-[a-z0-9]{1,8}){0,3}\z");

    internal static string NormalizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return "und";
        var code = language.ToLowerInvariant().Replace('_', '-');
        try { return CultureInfo.GetCultureInfo(code).ThreeLetterISOLanguageName; }
        catch (CultureNotFoundException) { return code.Length == 3 && code.All(char.IsAsciiLetterLower) ? code : "und"; }
    }
}

public sealed record MediaIdentity(string Title, string? TmdbId, string? ImdbId, long RuntimeMs)
{
    internal bool MatchesIds(string? tmdbId, string? imdbId)
    {
        var tmdbComparable = tmdbId is not null && TmdbId is not null;
        var imdbComparable = imdbId is not null && ImdbId is not null;
        return (tmdbComparable || imdbComparable)
            && (!tmdbComparable || tmdbId == TmdbId)
            && (!imdbComparable || imdbId == ImdbId);
    }
}

public sealed record AudioTrack(int Index, string Language, string Label);
