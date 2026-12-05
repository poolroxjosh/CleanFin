using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Globalization;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging;
namespace Jellyfin.Plugin.CleanFin;

public class MuteTranscodeProxy : DispatchProxy
{
    internal static bool Registered;
    internal static readonly AsyncLocal<string?> ActiveFilter = new();
    private ITranscodeManager _inner = null!;
    private ILogger<MuteTranscodeProxy> _logger = null!;
    public static ITranscodeManager Wrap(ITranscodeManager inner, ILogger<MuteTranscodeProxy> logger)
    {
        var proxy = Create<ITranscodeManager, MuteTranscodeProxy>();
        var impl = (MuteTranscodeProxy)(object)proxy;
        impl._inner = inner;
        impl._logger = logger;
        logger.LogInformation("CleanFin transcode proxy initialized");
        return proxy;
    }
    internal static string BuildFilter(string input)
    {
        var parts = input.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Length > 100) throw new FormatException("Specify 1-100 intervals.");
        var terms = new List<string>();
        foreach (var part in parts)
        {
            var pair = part.Split('-', StringSplitOptions.TrimEntries);
            if (pair.Length != 2 || !decimal.TryParse(pair[0], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var start) ||
                !decimal.TryParse(pair[1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var end) || start < 0 || end <= start || end > 86400)
                throw new FormatException("Invalid mute interval.");
            terms.Add($"between(t,{start.ToString(CultureInfo.InvariantCulture)},{end.ToString(CultureInfo.InvariantCulture)})");
        }
        return "volume=0:enable='" + string.Join("+", terms) + "'";
    }
    internal static string Inject(string command, string filter)
    {
        if (!Regex.IsMatch(command, @"(?:^|\s)-codec:a:0\s+(?!copy(?:\s|$))\S+")) throw new InvalidOperationException("Expected encoded audio.");
        if (Regex.IsMatch(command, @"(?:^|\s)-filter_complex(?:\s|$)")) throw new InvalidOperationException("Complex filter graphs are not supported by this experiment.");
        var existing = Regex.Matches(command, "(?:^|\\s)(?:-af|-filter:a(?::0)?)\\s+(?:\"([^\"]*)\"|([^\\s]+))");
        if (existing.Count > 1) throw new InvalidOperationException("Multiple audio filters.");
        if (existing.Count == 1)
        {
            var m = existing[0];
            var graph = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            return command[..m.Index] + " -af \"" + graph + "," + filter + "\"" + command[(m.Index+m.Length)..];
        }
        var output = Regex.Match(command, @"\s-y\s");
        if (!output.Success) throw new InvalidOperationException("Unrecognized output arguments.");
        return command.Insert(output.Index, " -af \"" + filter + "\"");
    }
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod is null) throw new InvalidOperationException();
        if (targetMethod.Name == "StartFfMpeg" && ActiveFilter.Value is string filter)
        {
            if (args is null || args.Length < 3 || args[2] is not string command) throw new InvalidOperationException("Unexpected transcode signature.");
            var seek = Regex.Match(command, @"(?:^|\s)-ss\s+(\S+)");
            var copyTimestamps = Regex.IsMatch(command, @"(?:^|\s)-copyts(?:\s|$)");
            _logger.LogInformation("CleanFin timeline: seek={Seek} copyTimestamps={CopyTimestamps}; filter uses input audio PTS", seek.Success ? seek.Groups[1].Value : "none", copyTimestamps);
            args[2] = Inject(command, filter);
            _logger.LogInformation("CleanFin mute filter injected: {Filter}", filter);
        }
        try { return targetMethod.Invoke(_inner, args); }
        catch (TargetInvocationException ex) when (ex.InnerException is not null) { ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); throw; }
    }
}
