using System;
using System.Collections.Generic;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.PaymentTracker;

/// <summary>Plugin-Einstiegspunkt.</summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public const string PluginGuid = "7c1f5a3e-4b2d-4e8a-9a61-3d5f0c2b8e47";

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "Payment Tracker";

    public override Guid Id => Guid.Parse(PluginGuid);

    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = "PaymentTracker",
            DisplayName = "Zahlungsstatus",
            EmbeddedResourcePath = GetType().Namespace + ".Web.paymentTracker.html",
            EnableInMainMenu = true,
            MenuSection = "server",
            MenuIcon = "payments"
        };
    }
}
