using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
namespace Jellyfin.Plugin.CleanFin;
public sealed class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    internal string RecordDirectory { get; }
    public static Plugin? Instance { get; private set; }
    public Plugin(IApplicationPaths paths, IXmlSerializer serializer) : base(paths, serializer) { RecordDirectory = System.IO.Path.Combine(paths.DataPath, "cleanfin-records"); Instance = this; }
    public override string Name => "CleanFin";
    public override Guid Id => Guid.Parse("9f1b4f36-5a6e-4d80-8a2b-44f70b9a1c35");
    public override string Description => "Curated content filtering records and server-rendered playback.";
    public IEnumerable<PluginPageInfo> GetPages() => new[] { new PluginPageInfo { Name = Name, EmbeddedResourcePath = "Jellyfin.Plugin.CleanFin.Configuration.configPage.html" }, new PluginPageInfo { Name = "CleanFinDetection", EmbeddedResourcePath = "Jellyfin.Plugin.CleanFin.Configuration.detection.html" } };
}