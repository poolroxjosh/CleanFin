using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.CleanFin;

public sealed class FilteredStream(IMediaEncoder encoder, IHostApplicationLifetime host, ILogger<FilteredStream> logger)
{
    private const int SegmentMs = 6000;
    private readonly object _gate = new();
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _workers = new(3);

    internal sealed record Session(string Key, Guid User, Guid Item, MediaSelection Media,
        (long Start, long End)[] Segments, (long Start, long End)[] Mutes, DateTimeOffset Expires);

    internal static (long Start, long End)[] Split(RenderPlan plan) => plan.Keep.SelectMany(range =>
    {
        var length = range.End - range.Start;
        var count = (int)((length + SegmentMs - 1) / SegmentMs);
        return Enumerable.Range(0, count)
            .Select(index => (range.Start + length * index / count, range.Start + length * (index + 1) / count));
    }).ToArray();

    internal Session Start(Guid user, Guid item, MediaSelection media, RenderPlan plan)
    {
        var session = new Session(RandomNumberGenerator.GetHexString(48), user, item, media, Split(plan), plan.Mutes, DateTimeOffset.UtcNow.AddHours(12));
        lock (_gate)
        {
            foreach (var key in _sessions.Where(p => p.Value.Expires <= DateTimeOffset.UtcNow).Select(p => p.Key).ToArray())
                _sessions.Remove(key);
            if (_sessions.Count >= 128) _sessions.Remove(_sessions.Values.MinBy(s => s.Expires)!.Key);
            _sessions.Add(session.Key, session);
        }
        return session;
    }

    internal Session? Find(string key)
    {
        lock (_gate)
            return _sessions.GetValueOrDefault(key) is { } session && session.Expires > DateTimeOffset.UtcNow ? session : null;
    }

    internal static string Playlist(Session session)
    {
        var playlist = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:7\n#EXT-X-PLAYLIST-TYPE:VOD\n#EXT-X-INDEPENDENT-SEGMENTS\n");
        for (var index = 0; index < session.Segments.Length; index++)
        {
            if (index > 0) playlist.Append("#EXT-X-DISCONTINUITY\n");
            var segment = session.Segments[index];
            playlist.Append("#EXTINF:").Append(((segment.End - segment.Start) / 1000m).ToString(CultureInfo.InvariantCulture)).Append(",\n");
            playlist.Append("segment/").Append(index).Append(".ts\n");
        }
        return playlist.Append("#EXT-X-ENDLIST\n").ToString();
    }

    internal async Task<FileStream> Render(Session session, int index, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, host.ApplicationStopping);
        deadline.CancelAfter(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        await _workers.WaitAsync(token);
        var file = Path.Combine(Path.GetTempPath(), "cleanfin-" + Guid.NewGuid().ToString("N") + ".ts");
        try
        {
            if (!session.Media.FileMatches()) throw new IOException("The CleanFin media file changed.");
            var (start, end) = session.Segments[index];
            var mute = session.Mutes.Where(r => r.End > start && r.Start < end)
                .Select(r => new FilterRange(r.Start, r.End, "mute", "language"));
            var plan = RenderPlan.Create(mute, start, end);
            using var process = Process.Start(plan.Command(encoder.EncoderPath, session.Media, file, start, preview: false, transportStream: true))
                ?? throw new IOException("FFmpeg did not start.");
            var errors = process.StandardError.ReadToEndAsync();
            var progress = process.StandardOutput.ReadToEndAsync();
            try { await process.WaitForExitAsync(token); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                throw;
            }

            var error = await errors;
            await progress;
            if (process.ExitCode != 0 || !File.Exists(file) || new FileInfo(file).Length == 0 || !session.Media.FileMatches())
            {
                logger.LogDebug("CleanFin FFmpeg segment failed: {Error}", error);
                throw new IOException("FFmpeg could not render the filtered segment.");
            }
            return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536,
                FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        }
        catch
        {
            File.Delete(file);
            throw;
        }
        finally { _workers.Release(); }
    }
}
