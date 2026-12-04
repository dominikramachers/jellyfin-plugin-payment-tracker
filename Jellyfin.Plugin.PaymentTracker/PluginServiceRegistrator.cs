using Jellyfin.Plugin.PaymentTracker.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.PaymentTracker;

public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<PaymentStore>();
        serviceCollection.AddSingleton<ReminderService>();
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<ReminderService>());
    }
}
