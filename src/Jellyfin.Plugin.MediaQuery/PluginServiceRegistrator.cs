using Jellyfin.Plugin.MediaQuery.Backend;
using Jellyfin.Plugin.MediaQuery.Configuration;
using Jellyfin.Plugin.MediaQuery.Web;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.MediaQuery;

/// <summary>Registers the plugin's services with Jellyfin's DI container.</summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<SettingsProvider>();
        serviceCollection.AddSingleton<BackendClient>();
        serviceCollection.AddHttpClient(BackendClient.HttpClientName);
        serviceCollection.AddTransient<IStartupFilter, IndexHtmlInjectionStartupFilter>();
    }
}
