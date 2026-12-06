using System.Text.Json;

namespace Jellyfin.Plugin.CleanFin;

public sealed record SavedRecord(
    Guid Version,
    string Binding,
    string Source,
    bool Verified,
    PortableRecord Record,
    string? ProviderUrl = null);

internal static class LocalRecordStore
{
    private static readonly object WriteLock = new();

    private static string RecordPath(Guid item, Guid source, int audio) =>
        Path.Combine(Plugin.Instance!.RecordDirectory, "library", $"{item:N}-{source:N}-{audio}.json");

    public static SavedRecord? Read(Guid item, Guid source, int audio)
    {
        try
        {
            var record = JsonSerializer.Deserialize<SavedRecord>(File.ReadAllText(RecordPath(item, source, audio)), RecordEngine.Json)
                ?? throw new FormatException("The saved record is empty.");
            record.Record.Validate();
            return record with { Record = record.Record.RestoreRecordedWords() };
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public static SavedRecord? Write(Guid item, Guid source, int audio, Guid? expected, SavedRecord record)
    {
        lock (WriteLock)
        {
            if (Read(item, source, audio)?.Version != expected) return null;
            record = record with { Record = record.Record.RestoreRecordedWords() };
            var path = RecordPath(item, source, audio);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(record, RecordEngine.Json));
                File.Move(temporary, path, true);
                return record;
            }
            finally
            {
                File.Delete(temporary);
            }
        }
    }
}
