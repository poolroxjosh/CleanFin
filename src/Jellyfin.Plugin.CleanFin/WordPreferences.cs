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
    private static readonly IReadOnlyDictionary<string, string> Recognized = Families.Keys
        .SelectMany(word => new[] { (Text: word, Word: word), (Text: Mask(word), Word: word) })
        .GroupBy(pair => pair.Text, StringComparer.OrdinalIgnoreCase)
        .Where(group => group.Select(pair => Families[pair.Word]).Distinct().Count() == 1)
        .ToDictionary(group => group.Key, group => Families[group.First().Word], StringComparer.OrdinalIgnoreCase);

    private static readonly Regex WordPattern = new(
        @"(?<![a-z0-9*])(?:" + string.Join('|', Recognized.Keys.OrderByDescending(word => word.Length)
            .Select(word => Regex.Escape(word).Replace("-", "[- ]"))) + @")(?![a-z0-9*])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string PathFor(Guid user) => Path.Combine(Plugin.Instance!.RecordDirectory, "preferences", user.ToString("N") + ".json");

    internal static string Mask(string word) => string.Join('-', word.Split('-')
        .Select(part => part.Length > 2 ? part[0] + new string('*', part.Length - 2) + part[^1] : part));

    internal static object[] DisplayWords()
    {
        var labels = (Plugin.Instance?.Configuration.WordDisplayLabels ?? [])
            .Where(label => label is not null && Words.Contains(label.Word, StringComparer.Ordinal)
                && !string.IsNullOrWhiteSpace(label.Label) && label.Label.Length <= 40)
            .ToLookup(label => label.Word, StringComparer.Ordinal);
        return Words.Select(id => (object)new
        {
            id,
            label = labels[id].LastOrDefault()?.Label.Trim() ?? Mask(id).Replace('-', ' '),
            defaultLabel = Mask(id).Replace('-', ' '),
            variants = Families.Where(entry => entry.Value == id).Select(entry => new
            {
                word = entry.Key,
                masked = Mask(entry.Key)
            }).ToArray()
        }).ToArray();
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
        if (range.WordFamily is { } family) return !preferences.DisabledWords.Contains(family, StringComparer.Ordinal);
        if (range.Label is null) return true;

        var matches = WordPattern.Matches(range.Label).Select(match => Recognized[match.Value.Replace(' ', '-')]).ToArray();
        return matches.Length == 0 || matches.Any(word => !preferences.DisabledWords.Contains(word, StringComparer.Ordinal));
    }
}
