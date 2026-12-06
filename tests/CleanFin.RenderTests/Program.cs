using System.Diagnostics;
using Jellyfin.Plugin.CleanFin;

var directory = Path.Combine(Path.GetTempPath(), "cleanfin-render-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);
try
{
    var source = Path.Combine(directory, "source.mkv");
    var output = Path.Combine(directory, "filtered.mp4");
    var preview = Path.Combine(directory, "preview.mp4");
    var encoder = args.Length > 0 ? args[0] : "ffmpeg";

    // The only red footage lies inside the two skip regions. A constant tone spans the whole source.
    await Run(Command(encoder, "-hide_banner", "-v", "error", "-f", "lavfi", "-i", "color=blue:s=160x90:r=25:d=8",
        "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=8", "-vf",
        "drawbox=c=red:t=fill:enable='gte(t,1)*lt(t,3)+gte(t,6)*lt(t,7)'", "-c:v", "ffv1", "-c:a", "pcm_s16le", source));

    FilterRange[] events =
    [
        new(1000, 2500, "skip", "violence"),
        new(2000, 3000, "skip", "violence"),
        new(6000, 7000, "skip", "violence"),
        new(4000, 5000, "mute", "language")
    ];
    var identity = new MediaIdentity("Synthetic media", "123", null, 8000);
    var media = new MediaSelection(identity, new AudioTrack(7, "eng", "English"), source, 0, "test", 0, default);
    var plan = RenderPlan.Create(events, 0, identity.RuntimeMs);
    Require(plan.DurationMs == 5000 && plan.Keep.Length == 3, "Overlapping skips must be merged.");
    await Run(plan.Command(encoder, media, output, 0, preview: false));

    await CheckColors(output, expectedFrames: 125);
    var pcm = Path.Combine(directory, "audio.pcm");
    await Run(Command(encoder, "-v", "error", "-i", output, "-vn", "-ac", "1", "-ar", "48000", "-f", "s16le", pcm));
    var audio = await File.ReadAllBytesAsync(pcm);
    Require(Rms(audio, 1.3, 1.8) > 300, "The tone is present before the mute.");
    Require(Rms(audio, 2.15, 2.8) < 5, "Audio inside the mute is silent.");
    Require(Rms(audio, 3.15, 3.7) > 300, "The tone returns after the mute.");
    Require(Math.Abs(audio.Length / 96000.0 - 5) < .05, "Audio follows the condensed video timeline.");

    var clipped = RenderPlan.Create(events, 2000, 4200);
    await Run(clipped.Command(encoder, media, preview, 2000, preview: true));
    await CheckColors(preview, expectedFrames: 30);

    var record = new PortableRecord(1, 1, "Synthetic media", "123", null, "Fixture", 8000, "eng", events);
    record.Validate();
    Require(record.MatchesIdentity(identity) && record.MatchesTrack(media), "The fixture matches this edition candidate and track.");
    Require(!record.MatchesIdentity(identity with { TmdbId = "321" }), "A conflicting title ID is rejected.");
    Require(!record.MatchesTrack(media with { Track = new AudioTrack(1, "fra", "French") }), "A mismatched audio language is rejected.");
    Require(!record.MatchesTrack(media with { Identity = identity with { RuntimeMs = 10000 } }), "A mismatched runtime is rejected.");
    foreach (var (input, expected) in new[] { ("und", "und"), ("ivl", "und"), ("en-US", "eng"), ("fre", "fra"), ("qaa", "qaa") })
        Require(PortableRecord.NormalizeLanguage(input) == expected && PortableRecord.NormalizeLanguage(expected) == expected,
            "Audio language normalization must be stable for " + input);
    Require((record with { AudioLanguage = "und" }).MatchesTrack(media with { Track = new AudioTrack(7, "und", "Unknown") }),
        "A new manual record must save against the same unspecified track.");
    Require((record with { AudioLanguage = "ivl" }).MatchesTrack(media with { Track = new AudioTrack(7, "und", "Unknown") }),
        "Legacy unspecified language codes remain compatible.");
    Require(!(record with { Events = [new(7800, 8000, "mute", "language")] })
        .MatchesTrack(media with { Identity = identity with { RuntimeMs = 7900 } }), "Reject an event past the actual video runtime.");

    var standard = new CatalogEntry("123", null, "Theatrical", 8000, "en", 1, "regular.json");
    var other = standard with { Edition = "Extended", Path = "extended.json" };
    Require(MetadataRepository.MatchingEditions(media, [standard], 1).SequenceEqual([standard]), "One exact catalog edition can sync.");
    Require(MetadataRepository.MatchingEditions(media, [standard with { RuntimeMs = 8100 }], 1).Length == 0,
        "Approximate runtimes require manual review.");
    Require(MetadataRepository.MatchingEditions(media, [standard, other], 1).Length == 0
        && MetadataRepository.MatchingEditions(media, [standard], 2).Length == 0, "Ambiguous cuts must remain manual.");
    Require(MetadataRepository.MatchingEditions(media with { Path = "Synthetic media - Extended.mkv" }, [standard, other], 2)
        .SequenceEqual([other]), "An explicitly named matching release can resolve ambiguity.");
    Require(MetadataRepository.MatchingEditions(media with { Path = "Synthetic media - Extended.mkv" }, [standard], 1).Length == 0,
        "An explicitly named different cut must remain manual.");

    var preferences = new UserFilterPreferences(true, ["fuck"]);
    var oldLabel = new FilterRange(100, 200, "mute", "language", WordPreferences.Mask("motherfucking"));
    Require(!WordPreferences.Includes(preferences, oldLabel)
        && !WordPreferences.Includes(preferences, oldLabel with { Label = "fucking" })
        && !WordPreferences.Includes(preferences, oldLabel with { Label = "Custom label", WordFamily = "fuck" }),
        "A single choice applies to masked, literal, and explicitly tagged variants.");
    Require(WordPreferences.Includes(preferences, oldLabel with { Label = "h**l" })
        && WordPreferences.Includes(preferences, events[0]), "Other words and categories keep their own behavior.");
    Require(!WordPreferences.Includes(preferences with { Enabled = false }, oldLabel with { Label = "h**l" }),
        "Account filtering can be switched off.");
    var recovered = WordPreferences.RestoreRecordedWord(oldLabel with { WordFamily = "fuck" });
    Require(recovered is { Label: "motherfucking", Word: "motherfucking", WordFamily: "fuck" },
        "Recover the literal variant from an older masked draft.");
    var literal = WordPreferences.RestoreRecordedWord(oldLabel with { Label = "fuckers" });
    Require(literal is { Label: "fuckers", Word: "fuckers" }
        && !WordPreferences.Includes(preferences, literal), "New records use the literal variant in the filter.");
    var rawRecord = (record with { Events = [recovered] }).RestoreRecordedWords();
    rawRecord.Validate();
    var payload = System.Text.Json.JsonSerializer.Serialize(rawRecord, RecordEngine.Json);
    Require(payload.Contains("\"word\": \"motherfucking\"", StringComparison.Ordinal) && !payload.Contains('*'),
        "Export JSON contains the actual word.");
    Require(WordPreferences.RestoreRecordedWord(oldLabel with { Label = "x***z" }) is { Label: "x***z", Word: null },
        "Legacy annotations with no recoverable dictionary match must not be guessed.");
    var variants = WordPreferences.AsVariants(new(true, ["fuck", "asshole"]));
    Require(variants.DisabledWords.Contains("motherfucker") && variants.DisabledWords.Contains("asshole")
        && !variants.DisabledWords.Contains("jackass"), "Retain existing account choices when adding individual variants.");
    Require(WordDictionary.Group("asshole") == "ass"
        && WordPreferences.Includes(new(true, ["fuck"], 1), new(0, 100, "mute", "language", Word: "fucking"))
        && !WordPreferences.Includes(new(true, ["fuck"], 1), new(0, 100, "mute", "language", Word: "fuck")),
        "Parents group related words and a variant choice applies only to that word.");
    var scanned = SubtitleScanner.Scan("1\n00:00:00,100 --> 00:00:01,100\nMother-fucking jackass, damnit. Class, passage.\n", RecordEngine.Words);
    Require(scanned.Select(e => e.ContentId).ToHashSet().SetEquals(
        ["language.en.motherfucking", "language.en.jackass", "language.en.damnit"]),
        "Scan compound, inflected, and alternate spellings on word boundaries.");

    var split = FilteredStream.Split(RenderPlan.Create([new(6001, 6410, "skip", "violence")], 0, 8000));
    Require(split[0].Start == 0 && split[1].End == 6001 && split[2].Start == 6410
        && split.All(range => range.End - range.Start is >= 100 and <= 6000),
        "HLS segments exclude skips without leaving a tiny tail.");
    var stream = new FilteredStream.Session("test", Guid.Empty, Guid.Empty, media, split, [], DateTimeOffset.UtcNow);
    Require(FilteredStream.Playlist(stream).Contains("#EXTINF:3,", StringComparison.Ordinal)
        && FilteredStream.Playlist(stream).Contains("#EXT-X-DISCONTINUITY", StringComparison.Ordinal),
        "The HLS manifest declares durations and independent timestamp resets.");
    Console.WriteLine("Passed record matching, catalog edition selection, word preferences, and decoded filtered playback.");
}
finally
{
    Directory.Delete(directory, true);
}

async Task CheckColors(string file, int expectedFrames)
{
    var pixels = file + ".rgb";
    await Run(Command(args.Length > 0 ? args[0] : "ffmpeg", "-v", "error", "-i", file, "-an", "-vf", "scale=1:1",
        "-threads", "1", "-pix_fmt", "rgb24", "-fps_mode", "passthrough", "-f", "rawvideo", pixels));
    var rgb = await File.ReadAllBytesAsync(pixels);
    Require(Math.Abs(rgb.Length / 3 - expectedFrames) <= 1, "Unexpected delivered frame count: " + rgb.Length / 3);
    for (var frame = 0; frame < rgb.Length; frame += 3)
        Require(rgb[frame] < 50 && rgb[frame + 2] > 150, "Skipped red footage leaked into the rendered output.");
}

static double Rms(byte[] pcm, double start, double end)
{
    var sampleCount = (int)((end - start) * 48000);
    var first = (int)(start * 48000);
    double squareSum = 0;
    for (var i = first; i < first + sampleCount; i++)
    {
        var sample = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i * 2, 2));
        squareSum += (double)sample * sample;
    }
    return Math.Sqrt(squareSum / sampleCount);
}

static ProcessStartInfo Command(string executable, params string[] arguments)
{
    var info = new ProcessStartInfo(executable) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
    foreach (var argument in arguments) info.ArgumentList.Add(argument);
    return info;
}

static async Task Run(ProcessStartInfo info)
{
    using var process = Process.Start(info) ?? throw new InvalidOperationException("FFmpeg did not start.");
    var stderr = process.StandardError.ReadToEndAsync();
    var stdout = process.StandardOutput.ReadToEndAsync();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    try { await process.WaitForExitAsync(timeout.Token); }
    catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
    await stdout;
    Require(process.ExitCode == 0, string.Join(" ", info.ArgumentList) + "\n" + await stderr);
}

static void Require(bool condition, string failure)
{
    if (!condition) throw new InvalidOperationException(failure);
}
