using System.Diagnostics;
using System.Globalization;

namespace Jellyfin.Plugin.CleanFin;

internal sealed record RenderPlan((long Start, long End)[] Keep, (long Start, long End)[] Mutes)
{
    public long DurationMs => Keep.Sum(r => r.End - r.Start);

    public static RenderPlan Create(IEnumerable<FilterRange> events, long start, long end)
    {
        var ranges = events.ToArray();
        var skips = Merge(ranges.Where(e => e.Action == "skip"), start, end);
        var keep = new List<(long Start, long End)>();
        var cursor = start;
        foreach (var skip in skips)
        {
            if (skip.Start > cursor) keep.Add((cursor, skip.Start));
            cursor = skip.End;
        }
        if (cursor < end) keep.Add((cursor, end));
        if (keep.Count == 0) throw new FormatException("These skips remove the entire playback range.");
        // Sub-frame islands can have audio with no video frame to synchronize against.
        if (skips.Count != 0 && keep.Any(r => r.End - r.Start < 100))
            throw new FormatException("Combine skips that leave less than 100 ms of video between them or at either end.");
        if (keep.Count > 101)
            throw new FormatException("Filtered playback supports up to 100 separated skips.");
        var mutes = Merge(ranges.Where(e => e.Action == "mute"), start, end);
        return new RenderPlan(keep.Select(r => (r.Start - start, r.End - start)).ToArray(),
            mutes.Select(r => (r.Start - start, r.End - start)).ToArray());
    }

    private static List<(long Start, long End)> Merge(IEnumerable<FilterRange> events, long start, long end)
    {
        var merged = new List<(long Start, long End)>();
        foreach (var range in events.OrderBy(e => e.StartMs).Where(e => e.EndMs > start && e.StartMs < end))
        {
            var low = Math.Max(start, range.StartMs);
            var high = Math.Min(end, range.EndMs);
            if (merged.Count > 0 && low <= merged[^1].End)
                merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, high));
            else
                merged.Add((low, high));
        }
        return merged;
    }

    internal ProcessStartInfo Command(string encoder, MediaSelection source, string output, long start, bool preview, bool transportStream = false)
    {
        var info = new ProcessStartInfo(encoder)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
        };
        void Add(params string[] args) { foreach (var arg in args) info.ArgumentList.Add(arg); }
        var width = preview ? 960 : 1920;
        var height = preview ? 540 : 1080;
        var graph = new List<string>();
        var video = $"[0:V:0]scale=w='min({width},iw)':h='min({height},ih)':force_original_aspect_ratio=decrease:force_divisible_by=2,format=yuv420p";
        var audio = $"[0:a:{source.AudioOrdinal}]aformat=sample_rates=48000:channel_layouts=stereo";
        foreach (var chunk in Mutes.Chunk(50))
        {
            var conditions = chunk.Select(r => $"gte(t,{Seconds(r.Start)})*lt(t,{Seconds(r.End)})");
            var multiplier = "not(" + string.Join("+", conditions) + ")";
            audio += $",aeval=exprs='val(0)*{multiplier}|val(1)*{multiplier}':c=stereo";
        }

        IEnumerable<string> Labels(string prefix) => Enumerable.Range(0, Keep.Length).Select(i => $"[{prefix}{i}]");
        graph.Add(video + (Keep.Length > 1 ? ",split=" + Keep.Length : "") + string.Concat(Labels("v")));
        graph.Add(audio + (Keep.Length > 1 ? ",asplit=" + Keep.Length : "") + string.Concat(Labels("a")));
        var outputs = new List<string>();
        for (var i = 0; i < Keep.Length; i++)
        {
            var bounds = $"start={Seconds(Keep[i].Start)}:end={Seconds(Keep[i].End)}";
            graph.Add($"[v{i}]trim={bounds},setpts=PTS-STARTPTS[video{i}]");
            graph.Add($"[a{i}]atrim={bounds},asetpts=PTS-STARTPTS,aformat=sample_fmts=fltp:channel_layouts=stereo[audio{i}]");
            outputs.Add($"[video{i}][audio{i}]");
        }

        var videoOutput = "[video0]";
        var audioOutput = "[audio0]";
        if (Keep.Length > 1)
        {
            videoOutput = "[video]";
            audioOutput = "[audio]";
            graph.Add(string.Concat(outputs) + $"concat=n={Keep.Length}:v=1:a=1" + videoOutput + audioOutput);
        }

        Add("-nostdin", "-hide_banner", "-v", "error", "-xerror", "-progress", "pipe:1", "-ss", Seconds(start), "-i", source.Path,
            "-filter_complex_threads", "2", "-filter_complex", string.Join(";", graph), "-map", videoOutput, "-map", audioOutput,
            "-map_metadata", "-1", "-map_chapters", "-1", "-sn", "-dn", "-fps_mode", "vfr", "-enc_time_base:v", "1:1000", "-c:v", "libx264",
            "-threads", "2", "-preset", "veryfast", "-crf", "22", "-c:a", "aac", "-b:a", "160k");
        if (transportStream) Add("-maxrate", "6000k", "-bufsize", "12000k", "-f", "mpegts", "-muxdelay", "0");
        else Add("-movflags", "+faststart");
        Add("-y", output);
        return info;
    }

    private static string Seconds(long ms) => (ms / 1000m).ToString(CultureInfo.InvariantCulture);
}
