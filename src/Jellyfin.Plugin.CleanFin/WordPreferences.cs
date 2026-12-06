using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.CleanFin;

public sealed class WordDisplayLabel
{
    public string Word { get; set; } = "";
    public string Label { get; set; } = "";
}

public sealed record UserFilterPreferences(bool Enabled, string[] DisabledWords);

internal static class WordPreferences
{
    internal static readonly IReadOnlyDictionary<string, string> Families = RecordEngine.Words.ToDictionary(
        word => word, word => word switch
        {
            "fucking" or "fucked" or "fucker" or "fuckin" or "fucks" or "fuckers"
                or "motherfucker" or "motherfucking" or "motherfuckers" or "motherfuckin" => "fuck",
            "bullshit" or "shitty" or "shits" or "shitting" or "bullshitting" => "shit",
            "assholes" => "asshole",
            "bastards" => "bastard",
            "dicks" => "dick",
            "dammit" => "damn",
            "goddammit" => "goddamn",
            "bitches" => "bitch",
            _ => word
        }, StringComparer.Ordinal);

    internal static readonly string[] Words = Families.Values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    private static readonly ILookup<string, string> MaskedWords = Families.Keys
        .ToLookup(Mask, StringComparer.OrdinalIgnoreCase);

    private static readonly Regex WordPattern = new(
        @"(?<![a-z0-9*])(?:" + string.Join('|', Families.Keys.Concat(MaskedWords.Select(group => group.Key))
            .Distinct(StringComparer.Ordinal).OrderByDescending(word => word.Length)
            .Select(word => Regex.Escape(word).Replace("-", "[- ]"))) + @")(?![a-z0-9*])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string PathFor(Guid user) => Path.Combine(Plugin.Instance!.RecordDirectory, "preferences", user.ToString("N") + ".json");

    internal static string Mask(string word) => string.Join('-', word.Split('-')
        .Select(part => part.Length > 2 ? part[0] + new string('*', part.Length - 2) + part[^1] : part));

    internal sealed record DisplayWord(string Id, string Word, string Label, string DefaultLabel);

    internal static DisplayWord[] DisplayWords()
    {
        var labels = (Plugin.Instance?.Configuration.WordDisplayLabels ?? [])
            .Where(label => label is not null && Words.Contains(label.Word, StringComparer.Ordinal)
                && !string.IsNullOrWhiteSpace(label.Label) && label.Label.Length <= 40)
            .ToLookup(label => label.Word, StringComparer.Ordinal);
        return Words.Select(id =>
        {
            var defaultLabel = Mask(id).Replace('-', ' ');
            return new DisplayWord(id, id.Replace('-', ' '), labels[id].LastOrDefault()?.Label.Trim() ?? defaultLabel, defaultLabel);
        }).ToArray();
    }

    private static IEnumerable<string> MatchingWords(string text)
    {
        var key = text.ToLowerInvariant().Replace(' ', '-');
        return Families.ContainsKey(key) ? [key] : MaskedWords[key];
    }

    internal static FilterRange RestoreRecordedWord(FilterRange range)
    {
        if (!IsLanguage(range.Category) || range.Label is not { } label) return range;

        // Older versions used masks as labels. Recover the exact word only when the
        // mask, and the recorded family if present, identify a single dictionary entry.
        string[] Resolve(string value) => MatchingWords(value)
            .Where(word => range.WordFamily is null || Families[word] == range.WordFamily).ToArray();

        var exact = Resolve(label.Trim());
        var word = range.Word ?? (exact.Length == 1 ? exact[0] : null);
        return range with
        {
            Word = word,
            Label = WordPattern.Replace(label, match =>
            {
                if (!match.Value.Contains('*')) return match.Value;
                var matches = Resolve(match.Value);
                if (word is not null && matches.Contains(word, StringComparer.Ordinal)) return word.Replace('-', ' ');
                return matches.Length == 1 ? matches[0].Replace('-', ' ') : match.Value;
            })
        };
    }

    internal static UserFilterPreferences Read(Guid user)
    {
        try
        {
            return JsonSerializer.Deserialize<UserFilterPreferences>(File.ReadAllText(PathFor(user)), RecordEngine.Json)
                ?? throw new IOException("CleanFin preferences file was empty.");
        }
        catch (FileNotFoundException) { return new(false, []); }
        catch (DirectoryNotFoundException) { return new(false, []); }
    }

    internal static void Write(Guid user, UserFilterPreferences preferences)
    {
        if (preferences.DisabledWords is null || preferences.DisabledWords.Length > Words.Length
            || preferences.DisabledWords.Any(word => !Words.Contains(word, StringComparer.Ordinal)))
            throw new FormatException("Choose words from the CleanFin dictionary.");

        var path = PathFor(user);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(preferences with
            {
                DisabledWords = preferences.DisabledWords.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()
            }, RecordEngine.Json));
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    internal static bool IsLanguage(string category) => category.Equals("language", StringComparison.Ordinal)
        || category.StartsWith("language.", StringComparison.Ordinal);

    internal static bool Includes(UserFilterPreferences preferences, FilterRange range)
    {
        if (!preferences.Enabled) return false;
        if (!IsLanguage(range.Category)) return true;
        if (range.Word is { } word) return !preferences.DisabledWords.Contains(Families[word], StringComparer.Ordinal);
        if (range.WordFamily is { } family) return !preferences.DisabledWords.Contains(family, StringComparer.Ordinal);
        if (range.Label is null) return true;

        var matches = WordPattern.Matches(range.Label).SelectMany(match => MatchingWords(match.Value))
            .Select(word => Families[word]).Distinct(StringComparer.Ordinal).ToArray();
        return matches.Length == 0 || matches.Any(word => !preferences.DisabledWords.Contains(word, StringComparer.Ordinal));
    }
}
