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
    public const int DictionaryVersion = 2;
    public static readonly string[] Words = ["fuck","fucking","motherfucker","shit","bullshit","damn","hell","bitch","asshole","bastard","goddamn","oh-my-god","fucked","fucker","motherfucking","shitty","dammit","goddammit","bitches","ass","piss","crap","dick","jesus-christ"];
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
    public static FilteringRecord Load(Guid item)
    {
        var path = Path.Combine(Plugin.Instance!.RecordDirectory,item.ToString("N")+".json");
        var r = JsonSerializer.Deserialize<FilteringRecord>(File.ReadAllText(path),Json) ?? throw new FormatException("Empty record.");
        Validate(r);
        if (r.ItemId != item) throw new FormatException("Record item mismatch.");
        return r;
    }
    private static readonly object WriteLock=new();
    public static bool TryReplace(FilteringRecord r,string original)
    {
        lock(WriteLock){if(JsonSerializer.Serialize(Load(r.ItemId),Json)!=original)return false;Save(r,true);return true;}
    }
    public static void Save(FilteringRecord r,bool scanned=false)
    {
        lock(WriteLock) SaveCore(r,scanned);
    }
    private static void SaveCore(FilteringRecord r, bool scanned)
    {
        Validate(r);
        // Manual records never assert complete dictionary coverage.
        r.ReviewStatus = r.Events.Count>0 && r.Events.All(e=>e.TimingPrecision=="manual") ? "events-reviewed" : "unreviewed";
        if (!scanned) r.AnalyzerVersion = "manual";
        var dir = Plugin.Instance!.RecordDirectory;
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir,r.ItemId.ToString("N")+".json");
        var temp = path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { File.WriteAllText(temp,JsonSerializer.Serialize(r,Json)); File.Move(temp,path,true); }
        finally { if(File.Exists(temp)) File.Delete(temp); }
    }
}
