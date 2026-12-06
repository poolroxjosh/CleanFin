using MediaBrowser.Model.Plugins;
namespace Jellyfin.Plugin.CleanFin;
public sealed class PluginConfiguration : BasePluginConfiguration
{
    public bool AutomaticMetadataSync { get; set; } = true;
    public WordDisplayLabel[] WordDisplayLabels { get; set; } = [];
    public bool OfficialProviderEnabled { get; set; } = true;
    public MetadataProvider[] MetadataProviders { get; set; } = [];
    public bool DiagnosticsEnabled { get; set; }
    public bool UseLocalRecord { get; set; }
    public int PaddingBeforeMs { get; set; } = 100;
    public int PaddingAfterMs { get; set; } = 100;
    public bool MuteEnabled { get; set; }
    public string MuteIntervals { get; set; } = "10-15,30-35,50-55";
    public bool AudioProbeEnabled { get; set; }
    public string TestUserId { get; set; } = string.Empty;
    public string TestItemId { get; set; } = string.Empty;
}