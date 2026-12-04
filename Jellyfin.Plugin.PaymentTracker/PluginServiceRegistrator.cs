using Jellyfin.Plugin.PaymentTracker.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.PaymentTracker;

public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<PaymentStore>();
        serviceCollection.AddSingleton<ReminderService>();
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<ReminderService>());

        // Trägt das Banner-Skript über das Plugin File Transformation in die Weboberfläche ein (falls installiert).
        serviceCollection.AddHostedService<FileTransformationIntegration>();

        // Sperrt die Wiedergabe für Nutzer mit offenem Hinweis (nur wenn in den Einstellungen aktiviert).
        serviceCollection.Configure<MvcOptions>(o => o.Filters.Add<PlaybackBlockFilter>());
    }
}
