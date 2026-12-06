using System.Text.Json;
using System.Globalization;
namespace Jellyfin.Plugin.CleanFin;

public sealed class FilteringRecord
{
    public int SchemaVersion { get; set; } = 1;
    public int RecordRevision { get; set; } = 1;
    public int DictionaryVersion { get; set; } = 1;
    public string AnalyzerVersion { get; set; } = "manual";
    public string ReviewStatus { get; set; } = "unreviewed";
    public Guid ItemId { get; set; }
    public Guid MediaSourceId { get; set; }
    public int AudioStreamIndex { get; set; } = -1;
    public List<FilterEvent> Events { get; set; } = new();
}
public sealed class FilterEvent
{
    public long StartMs { get; set; }
    public long EndMs { get; set; }
    public string ContentId { get; set; } = "";
    public string? CueText {get;set;}
    public long? OriginalCueStartMs { get; set; }
    public long? OriginalCueEndMs { get; set; }
    public string TimingSource { get; set; } = "manual";
    public string TimingPrecision { get; set; } = "unknown";
}
public static class RecordEngine
{
    public const int DictionaryVersion = 3;
    public static readonly string[] Words = ["fuck","fucking","motherfucker","shit","bullshit","damn","hell","bitch","asshole","bastard","goddamn","oh-my-god","fucked","fucker","motherfucking","shitty","dammit","goddammit","bitches","ass","piss","crap","dick","jesus-christ","fuckin","fucks","fuckers","motherfuckers","motherfuckin","shits","shitting","bullshitting","assholes","bastards","dicks"];
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public static void Validate(FilteringRecord r)
    {
        if (r.SchemaVersion != 1 || r.RecordRevision < 1 || r.DictionaryVersion < 1 || r.DictionaryVersion > DictionaryVersion || r.ItemId == Guid.Empty || r.MediaSourceId == Guid.Empty || r.AudioStreamIndex < 0 || r.Events is null || r.Events.Count > 1000) throw new FormatException("Invalid record header or event count.");
        foreach (var e in r.Events)
            if (e is null || e.StartMs < 0 || e.EndMs <= e.StartMs || e.EndMs > 86400000 || !Words.Any(w => e.ContentId == "language.en." + w)) throw new FormatException("Invalid event or unknown content ID.");
    }
    public static string Intervals(FilteringRecord r, int before, int after)
    {
        Validate(r);
        if (before < 0 || before > 1000 || after < 0 || after > 1000) throw new FormatException("Padding must be 0-1000 ms.");
        var merged = new List<(long Start,long End)>();
        foreach (var e in r.Events.OrderBy(e => e.StartMs))
        {
            var start = Math.Max(0,e.StartMs-before);
            var end = Math.Min(86400000,e.EndMs+after);
            if (merged.Count > 0 && start <= merged[^1].End) merged[^1] = (merged[^1].Start,Math.Max(merged[^1].End,end));
            else merged.Add((start,end));
        }
        if (merged.Count > 100) throw new FormatException("Experimental playback supports at most 100 merged intervals.");
        return string.Join(",",merged.Select(x => (x.Start/1000m).ToString(CultureInfo.InvariantCulture)+"-"+(x.End/1000m).ToString(CultureInfo.InvariantCulture)));
    }
    private static string AnalysisKey(Guid source, int audio, string binding) =>
        FormattableString.Invariant($"{source:N}-{audio}-{binding}");

    private static string PathFor(Guid item, string? binding) => binding is null
        ? Path.Combine(Plugin.Instance!.RecordDirectory, item.ToString("N") + ".json")
        : Path.Combine(Plugin.Instance!.RecordDirectory, "analysis", item.ToString("N") + "-" + binding + ".json");

    public static FilteringRecord Load(Guid item) => Read(item, null);

    internal static FilteringRecord? LoadAnalysis(Guid item, Guid source, int audio, string binding)
    {
        try
        {
            var key = AnalysisKey(source, audio, binding);
            var result = File.Exists(PathFor(item, key)) ? Read(item, key) : Load(item);
            return result.MediaSourceId == source && result.AudioStreamIndex == audio ? result : null;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static FilteringRecord Read(Guid item, string? binding)
    {
        var r = JsonSerializer.Deserialize<FilteringRecord>(File.ReadAllText(PathFor(item, binding)), Json)
            ?? throw new FormatException("Empty record.");
        Validate(r);
        if (r.ItemId != item) throw new FormatException("Record item mismatch.");
        return r;
    }

    private static readonly object WriteLock = new();

    internal static void SaveAnalysis(FilteringRecord r, string binding)
    {
        lock (WriteLock)
        {
            var current = LoadAnalysis(r.ItemId, r.MediaSourceId, r.AudioStreamIndex, binding);
            r.RecordRevision = current is null ? 1 : checked(current.RecordRevision + 1);
            SaveCore(r, scanned: true, binding);
        }
    }

    public static bool TryReplace(FilteringRecord r, string original, string? binding = null)
    {
        lock (WriteLock)
        {
            var current = binding is null ? Load(r.ItemId) : LoadAnalysis(r.ItemId, r.MediaSourceId, r.AudioStreamIndex, binding);
            if (current is null || JsonSerializer.Serialize(current, Json) != original) return false;
            SaveCore(r, scanned: true, binding);
            return true;
        }
    }

    public static void Save(FilteringRecord r, bool scanned = false)
    {
        lock (WriteLock) SaveCore(r, scanned, null);
    }

    private static void SaveCore(FilteringRecord r, bool scanned, string? binding)
    {
        Validate(r);
        r.ReviewStatus = r.Events.Count > 0 && r.Events.All(e => e.TimingPrecision == "manual") ? "events-reviewed" : "unreviewed";
        if (!scanned) r.AnalyzerVersion = "manual";
        var path = PathFor(r.ItemId, binding is null ? null : AnalysisKey(r.MediaSourceId, r.AudioStreamIndex, binding));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(r, Json));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
