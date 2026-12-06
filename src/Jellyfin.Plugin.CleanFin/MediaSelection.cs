using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.CleanFin;

internal sealed record MediaSelection(MediaIdentity Identity, AudioTrack Track, string Path, int AudioOrdinal, string Binding, long Size, DateTime LastWriteUtc, bool HasCenterChannel = false, string? LegacyBinding = null)
{
    public string AnalysisBinding => LegacyBinding ?? Binding;

    public bool MatchesBinding(string? binding) => binding is not null && (binding == Binding || binding == LegacyBinding);

    public bool FileMatches()
    {
        var file = new FileInfo(Path);
        return file.Exists && file.Length == Size && file.LastWriteTimeUtc == LastWriteUtc;
    }
}

public sealed record SubtitleTrack(int Index, string Language, string Label, bool Forced);
public sealed record LibrarySource(Guid Id, string Name, long RuntimeMs, AudioTrack[] Tracks, SubtitleTrack[] Subtitles);

public sealed class MediaSelections(ILibraryManager library, IMediaSourceManager sources)
{
    public LibrarySource[] List(Guid itemId) => LocalSources(Item(itemId))
        .Select(s => new LibrarySource(Guid.Parse(s.Id), s.Name ?? "Video version", Runtime(s), Tracks(s), Subtitles(s)))
        .Where(s => s.Tracks.Length > 0)
        .ToArray();

    internal MediaSelection Resolve(Guid itemId, Guid sourceId, int audioIndex)
    {
        var item = Item(itemId);
        var source = LocalSources(item).FirstOrDefault(s => Guid.Parse(s.Id) == sourceId)
            ?? throw new FormatException("Select a local video version.");
        var track = Tracks(source).FirstOrDefault(t => t.Index == audioIndex)
            ?? throw new FormatException("Select an embedded audio track.");
        // Jellyfin may number sidecars together with embedded streams. FFmpeg opens only the media file.
        var embeddedAudio = EmbeddedAudio(source).ToList();
        var audioOrdinal = embeddedAudio.FindIndex(s => s.Index == audioIndex);
        var audio = embeddedAudio[audioOrdinal];
        var video = source.MediaStreams.First(s => s.Type == MediaStreamType.Video && !s.IsExternal && s.Index >= 0);
        var file = new FileInfo(source.Path);
        var runtime = Runtime(source);
        var title = item is MediaBrowser.Controller.Entities.TV.Episode episode
            ? string.Join(" — ", new[] { episode.SeriesName, item.Name }.Where(n => !string.IsNullOrWhiteSpace(n)))
            : item.Name;
        var identity = new MediaIdentity(title, item.GetProviderId(MediaBrowser.Model.Entities.MetadataProvider.Tmdb)?.Trim(), item.GetProviderId(MediaBrowser.Model.Entities.MetadataProvider.Imdb)?.Trim().ToLowerInvariant(), runtime);
        var size = file.Length;
        var lastWrite = file.LastWriteTimeUtc;
        string Bind(string language)
        {
            var key = FormattableString.Invariant($"{file.FullName}\n{size}\n{lastWrite.Ticks}\n{runtime}\n{video.Index}\n{track.Index}\n{language}");
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        }

        var legacyLanguage = LegacyLanguage(audio.Language);
        return new MediaSelection(identity, track, file.FullName, audioOrdinal, Bind(track.Language), size, lastWrite,
            audio.Channels >= 3 && audio.ChannelLayout?.Contains("5.1", StringComparison.Ordinal) == true,
            legacyLanguage == track.Language ? null : Bind(legacyLanguage));
    }

    private static string LegacyLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return "und";
        var code = language.ToLowerInvariant().Replace('_', '-');
        try { return CultureInfo.GetCultureInfo(code).ThreeLetterISOLanguageName; }
        catch (CultureNotFoundException) { return code.Length == 3 && code.All(char.IsAsciiLetterLower) ? code : "und"; }
    }

    private BaseItem Item(Guid itemId)
    {
        var item = library.GetItemById(itemId);
        return item is MediaBrowser.Controller.Entities.Movies.Movie or MediaBrowser.Controller.Entities.TV.Episode
            ? item
            : throw new FormatException("Select a movie or episode from the library.");
    }

    private IEnumerable<MediaSourceInfo> LocalSources(BaseItem item) => sources.GetStaticMediaSources(item, false)
        .Where(s => Guid.TryParse(s.Id, out _) && !s.IsRemote && !s.RequiresOpening && !s.IsInfiniteStream
            && Runtime(s) is > 0 and <= PortableRecord.MaxRuntimeMs
            && System.IO.Path.IsPathFullyQualified(s.Path ?? string.Empty) && File.Exists(s.Path)
            && s.MediaStreams.Any(stream => stream.Type == MediaStreamType.Video && !stream.IsExternal && stream.Index >= 0));

    private static long Runtime(MediaSourceInfo source) => (source.RunTimeTicks ?? 0) / TimeSpan.TicksPerMillisecond;

    private static SubtitleTrack[] Subtitles(MediaSourceInfo source) => source.MediaStreams
        .Where(s => s.Type == MediaStreamType.Subtitle && s.IsTextSubtitleStream && s.Index >= 0)
        .Select(s => new SubtitleTrack(s.Index, PortableRecord.NormalizeLanguage(s.Language),
            s.DisplayTitle ?? "Track " + s.Index.ToString(CultureInfo.InvariantCulture), s.IsForced))
        .ToArray();

    private static IEnumerable<MediaStream> EmbeddedAudio(MediaSourceInfo source) => source.MediaStreams
        .Where(s => s.Type == MediaStreamType.Audio && !s.IsExternal && s.Index >= 0)
        .OrderBy(s => s.Index);

    private static AudioTrack[] Tracks(MediaSourceInfo source) => EmbeddedAudio(source)
        .Select(s => new AudioTrack(s.Index, PortableRecord.NormalizeLanguage(s.Language), s.DisplayTitle ?? "Track " + s.Index.ToString(CultureInfo.InvariantCulture)))
        .ToArray();
}
