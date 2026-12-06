using System.Text.RegularExpressions;
using System.Globalization;
namespace Jellyfin.Plugin.CleanFin;
public static class SubtitleScanner
{
    private static readonly Regex Timing = new(@"(?m)^\s*(\d{1,3}:\d{2}:\d{2}[,.]\d{3})\s*-->\s*(\d{1,3}:\d{2}:\d{2}[,.]\d{3})[^\r\n]*\r?$");
    private static long Millis(string s)
    {
        var p=s.Replace(',', '.').Split(':');
        return (long.Parse(p[0],CultureInfo.InvariantCulture)*3600+long.Parse(p[1],CultureInfo.InvariantCulture)*60)*1000+(long)(decimal.Parse(p[2],CultureInfo.InvariantCulture)*1000);
    }
    public static List<FilterEvent> Scan(string text, IEnumerable<string> words)
    {
        if(text.Length>4_000_000) throw new FormatException("Subtitle too large.");
        var matches=Timing.Matches(text);
        if(matches.Count==0) throw new FormatException("No valid SRT cues.");
        var events=new List<FilterEvent>();
        var terms = words.ToHashSet(StringComparer.Ordinal);
        if (terms.Count == 0) return events;
        var pattern = WordDictionary.Matcher(terms);
        for(var i=0;i<matches.Count;i++)
        {
            var m=matches[i];
            var start=Millis(m.Groups[1].Value); var end=Millis(m.Groups[2].Value);
            if(end<=start) throw new FormatException("Invalid subtitle timing.");
            var tail=text[(m.Index+m.Length)..(i+1<matches.Count?matches[i+1].Index:text.Length)].TrimStart('\r','\n');
            var cue=Regex.Split(tail,@"\r?\n\s*\r?\n",RegexOptions.None,TimeSpan.FromSeconds(2))[0];
            cue=System.Net.WebUtility.HtmlDecode(Regex.Replace(cue,@"<[^>]*>|\{[^}]*\}",""));
            foreach (var word in pattern.Matches(cue).Select(match => WordDictionary.Normalize(match.Value)).Distinct(StringComparer.Ordinal))
                if (terms.Contains(word))
                    events.Add(new FilterEvent { StartMs = start, EndMs = end, ContentId = "language.en." + word,
                        CueText = cue, TimingSource = "subtitle", TimingPrecision = "cue" });
            if(events.Count>1000) throw new FormatException("Too many events for this experimental release.");
        }
        return events;
    }
}
