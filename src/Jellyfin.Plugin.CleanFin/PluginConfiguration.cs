using MediaBrowser.Model.Plugins;
namespace Jellyfin.Plugin.CleanFin;
public sealed class PluginConfiguration : BasePluginConfiguration
{
    public bool DiagnosticsEnabled { get; set; }
}