using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Mvc;
namespace Jellyfin.Plugin.CleanFin;
public sealed class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost applicationHost)
    {
        services.AddScoped<PlaybackDiagnosticsFilter>();
        services.Configure<MvcOptions>(options => options.Filters.AddService<PlaybackDiagnosticsFilter>());
    }
}
