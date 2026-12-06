using MediaBrowser.Controller;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Mvc;
namespace Jellyfin.Plugin.CleanFin;
public sealed class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost applicationHost)
    {
        var original = services.LastOrDefault(d => d.ServiceType == typeof(ITranscodeManager) && !d.IsKeyedService);
        if (original is not null && original.Lifetime == ServiceLifetime.Singleton)
        {
            services.Remove(original);
            services.AddSingleton<ITranscodeManager>(sp =>
            {
                var inner = (ITranscodeManager)(original.ImplementationInstance ?? original.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!));
                return MuteTranscodeProxy.Wrap(inner, sp.GetRequiredService<ILogger<MuteTranscodeProxy>>());
            });
            MuteTranscodeProxy.Registered = true;
        }
        services.AddScoped<PlaybackDiagnosticsFilter>();
        services.AddSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter, WebSettingsStartupFilter>();
        services.AddScoped<MediaSelections>();
        services.AddSingleton<FilteredPlayback>();
        services.AddSingleton<FilteredStream>();
        services.AddScoped<RegularPlaybackFilter>();
        services.Configure<MvcOptions>(options => options.Filters.AddService<RegularPlaybackFilter>());
        services.Configure<MvcOptions>(options => options.Filters.AddService<PlaybackDiagnosticsFilter>());
    }
}
