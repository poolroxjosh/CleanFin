using MediaBrowser.Model.Plugins;
namespace Jellyfin.Plugin.CleanFin;
public sealed class PluginConfiguration : BasePluginConfiguration
{
    public bool DiagnosticsEnabled { get; set; }
    public bool AudioProbeEnabled { get; set; }
    public string TestUserId { get; set; } = string.Empty;
    public string TestItemId { get; set; } = string.Empty;
}