using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.CleanFin;

internal static class WordDictionary
{
    // The first entry is the stable metadata family. Keep old IDs readable when adding variants.
    private static readonly string[][] Vocabulary =
    [
        ["ass", "asses", "jackass", "jackasses", "asswipe", "asswipes", "asshat", "asshats", "dumbass", "dumbasses", "smartass", "smartasses", "badass", "badasses", "half-ass", "half-assed", "hardass", "hardasses", "kiss-ass", "wiseass", "wiseasses"],
        ["asshole", "assholes"],
        ["bastard", "bastards"],
        ["bitch", "bitches", "bitching", "bitched", "bitchin", "bitchy", "bitchier", "bitchiest", "son-of-a-bitch", "sons-of-bitches"],
        ["crap", "craps", "crapped", "crapping", "crappy", "crappier", "crappiest"],
        ["damn", "damns", "damned", "damning", "dammit", "damnit", "damn-it", "damnation", "damn-you"],
        ["dick", "dicks", "dickhead", "dickheads", "dickwad", "dickwads"],
        ["fuck", "fucks", "fucking", "fuckin", "fucker", "fuckers", "fucked", "motherfucker", "motherfuckers", "motherfucking", "motherfuckin", "motherfuck", "motherfucks", "fuckup", "fuckups", "fuckface", "fuckfaces", "fuckwit", "fuckwits", "fuckhead", "fuckheads"],
        ["goddamn", "goddamns", "goddamned", "goddamning", "goddammit", "goddamnit"],
        ["hell", "hells", "hellish"],
        ["jesus-christ"],
        ["oh-my-god"],
        ["piss", "pisses", "pissed", "pissing", "pisser", "pissers"],
        ["shit", "shits", "shitting", "shittin", "shitty", "shittier", "shittiest", "bullshit", "bullshits", "bullshitted", "bullshitting", "bullshitter", "bullshitters", "shithead", "shitheads", "dipshit", "dipshits", "horseshit", "dogshit", "batshit", "chickenshit", "jackshit", "shitshow", "shitshows", "shitload", "shitloads", "shitstorm", "shitstorms"]
    ];

    internal static readonly IReadOnlyDictionary<string, string> Families = Vocabulary
        .SelectMany(group => group.Select(word => (Word: word, Family: group[0])))
        .ToDictionary(entry => entry.Word, entry => entry.Family, StringComparer.Ordinal);

    internal static string Group(string family) => family == "asshole" ? "ass" : family;

    internal static string Pattern(string word)
    {
        var text = Regex.Escape(word).Replace("-", @"[\s\p{Pd}]+");
        foreach (var compound in new[] { "mother", "jack", "bull", "god" })
        {
            if (word.StartsWith(compound, StringComparison.Ordinal) && word.Length > compound.Length
                && char.IsAsciiLetter(word[compound.Length]))
                return text.Insert(compound.Length, @"[\s\p{Pd}]*");
        }
        return text;
    }

    internal static Regex Matcher(IEnumerable<string> words) => new(
        @"(?<![\p{L}\p{N}])(?:" + string.Join('|', words.OrderByDescending(word => word.Length).Select(Pattern)) + @")(?![\p{L}\p{N}])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string Normalize(string text)
    {
        var word = Regex.Replace(text.ToLowerInvariant(), @"[\s\p{Pd}]+", "-");
        return Families.ContainsKey(word) ? word : word.Replace("-", "", StringComparison.Ordinal);
    }
}
