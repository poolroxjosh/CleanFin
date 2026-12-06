using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.CleanFin;

public sealed class WordDisplayLabel
{
    public string Word { get; set; } = "";
    public string Label { get; set; } = "";
}

public sealed record UserFilterPreferences(bool Enabled, string[] DisabledWords, int VariantVersion = 0);

internal static class WordPreferences
{
    internal static IReadOnlyDictionary<string, string> Families => WordDictionary.Families;
    internal static readonly string[] Words = Families.Values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    private static readonly ILookup<string, string> MaskedWords = Families.Keys
        .ToLookup(Mask, StringComparer.OrdinalIgnoreCase);

    private static readonly Regex WordPattern = new(
        @"(?<![a-z0-9*])(?:" + string.Join('|', Families.Keys.Concat(MaskedWords.Select(group => group.Key))
            .Distinct(StringComparer.Ordinal).OrderByDescending(word => word.Length)
            .Select(WordDictionary.Pattern)) + @")(?![a-z0-9*])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string PathFor(Guid user) => Path.Combine(Plugin.Instance!.RecordDirectory, "preferences", user.ToString("N") + ".json");

    internal static string Mask(string word) => string.Join('-', word.Split('-')
        .Select(part => part.Length > 2 ? part[0] + new string('*', part.Length - 2) + part[^1] : part));

    internal sealed record DisplayWord(string Id, string Word, string Label, string DefaultLabel, string Family, string Group);

    internal static DisplayWord[] DisplayWords()
    {
        var labels = (Plugin.Instance?.Configuration.WordDisplayLabels ?? [])
            .Where(label => label is not null && Families.ContainsKey(label.Word)
                && !string.IsNullOrWhiteSpace(label.Label) && label.Label.Length <= 40)
            .ToLookup(label => label.Word, StringComparer.Ordinal);
        return Families.Keys.Order(StringComparer.Ordinal).Select(id =>
        {
            var group = WordDictionary.Group(Families[id]);
            var existingDefault = Mask(id);
            var defaultLabel = (id != group && MaskedWords[existingDefault].Count() > 1
                ? id[0] + "*" + id[2..] : existingDefault).Replace('-', ' ');
            return new DisplayWord(id, id.Replace('-', ' '), labels[id].LastOrDefault()?.Label.Trim() ?? defaultLabel, defaultLabel, Families[id], group);
        }).ToArray();
    }

    private static IEnumerable<string> MatchingWords(string text)
    {
        var key = WordDictionary.Normalize(text);
        return Families.ContainsKey(key) ? [key] : MaskedWords[text.ToLowerInvariant().Replace(' ', '-')];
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
            var preferences = JsonSerializer.Deserialize<UserFilterPreferences>(File.ReadAllText(PathFor(user)), RecordEngine.Json)
                ?? throw new IOException("CleanFin preferences file was empty.");
            return AsVariants(preferences);
        }
        catch (FileNotFoundException) { return new(false, [], 1); }
        catch (DirectoryNotFoundException) { return new(false, [], 1); }
    }

    internal static void Write(Guid user, UserFilterPreferences preferences)
    {
        if (preferences.DisabledWords is null || preferences.DisabledWords.Length > Families.Count
            || preferences.VariantVersion is < 0 or > 1
            || preferences.DisabledWords.Any(word => word is null || !Families.ContainsKey(word)))
            throw new FormatException("Choose words from the CleanFin dictionary.");

        preferences = AsVariants(preferences);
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

    internal static UserFilterPreferences AsVariants(UserFilterPreferences preferences)
    {
        if (preferences.VariantVersion == 1) return preferences;
        return preferences with
        {
            DisabledWords = Families.Where(entry => preferences.DisabledWords.Contains(entry.Value, StringComparer.Ordinal))
                .Select(entry => entry.Key).ToArray(),
            VariantVersion = 1
        };
    }

    internal static bool IsLanguage(string category) => category.Equals("language", StringComparison.Ordinal)
        || category.StartsWith("language.", StringComparison.Ordinal);

    internal static bool Includes(UserFilterPreferences preferences, FilterRange range)
    {
        if (!preferences.Enabled) return false;
        if (!IsLanguage(range.Category)) return true;
        preferences = AsVariants(preferences);
        bool IsEnabled(string word) => !preferences.DisabledWords.Contains(word, StringComparer.Ordinal);
        if (range.Word is { } word) return IsEnabled(word);

        var candidates = range.Label is null ? [] : WordPattern.Matches(range.Label)
            .SelectMany(match => MatchingWords(match.Value))
            .Where(word => range.WordFamily is null || Families[word] == range.WordFamily).ToArray();
        if (candidates.Length == 0 && range.WordFamily is { } family)
            candidates = Families.Where(entry => entry.Value == family).Select(entry => entry.Key).ToArray();
        return candidates.Length == 0 || candidates.Any(IsEnabled);
    }
}
