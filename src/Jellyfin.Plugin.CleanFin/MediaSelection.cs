using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.CleanFin;

internal sealed record MediaSelection(MediaIdentity Identity, AudioTrack Track, string Path, int VideoIndex, string Binding, long Size, DateTime LastWriteUtc)
{
    public bool FileMatches()
    {
        var file = new FileInfo(Path);
        return file.Exists && file.Length == Size && file.LastWriteTimeUtc == LastWriteUtc;
    }
}

public sealed record LibrarySource(Guid Id, string Name, long RuntimeMs, AudioTrack[] Tracks);

public sealed class MediaSelections(ILibraryManager library, IMediaSourceManager sources)
{
    public LibrarySource[] List(Guid itemId) => LocalSources(Item(itemId))
        .Select(s => new LibrarySource(Guid.Parse(s.Id), s.Name ?? "Video version", Runtime(s), Tracks(s)))
        .Where(s => s.Tracks.Length > 0)
        .ToArray();

    internal MediaSelection Resolve(Guid itemId, Guid sourceId, int audioIndex)
    {
        var item = Item(itemId);
        var source = LocalSources(item).FirstOrDefault(s => Guid.Parse(s.Id) == sourceId)
            ?? throw new FormatException("Select a local video version.");
        var track = Tracks(source).FirstOrDefault(t => t.Index == audioIndex)
            ?? throw new FormatException("Select an embedded audio track.");
        var video = source.MediaStreams.First(s => s.Type == MediaStreamType.Video && !s.IsExternal && s.Index >= 0);
        var file = new FileInfo(source.Path);
        var runtime = Runtime(source);
        var title = item is MediaBrowser.Controller.Entities.TV.Episode episode
            ? string.Join(" — ", new[] { episode.SeriesName, item.Name }.Where(n => !string.IsNullOrWhiteSpace(n)))
            : item.Name;
        var identity = new MediaIdentity(title, item.GetProviderId(MediaBrowser.Model.Entities.MetadataProvider.Tmdb)?.Trim(), item.GetProviderId(MediaBrowser.Model.Entities.MetadataProvider.Imdb)?.Trim().ToLowerInvariant(), runtime);
        var size = file.Length;
        var lastWrite = file.LastWriteTimeUtc;
        var key = FormattableString.Invariant($"{file.FullName}\n{size}\n{lastWrite.Ticks}\n{runtime}\n{video.Index}\n{track.Index}\n{track.Language}");
        var binding = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return new MediaSelection(identity, track, file.FullName, video.Index, binding, size, lastWrite);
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

    private static AudioTrack[] Tracks(MediaSourceInfo source) => source.MediaStreams
        .Where(s => s.Type == MediaStreamType.Audio && !s.IsExternal && s.Index >= 0)
        .OrderBy(s => s.Index)
        .Select(s => new AudioTrack(s.Index, PortableRecord.NormalizeLanguage(s.Language), s.DisplayTitle ?? "Track " + s.Index.ToString(CultureInfo.InvariantCulture)))
        .ToArray();
}
