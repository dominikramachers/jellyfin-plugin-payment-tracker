using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.PaymentTracker;

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Tage nach Fälligkeit, ab denen der Hinweis erscheint.</summary>
    public int ReminderDaysAfterDue { get; set; } = 5;

    /// <summary>Hinweistext, {month} wird durch die offenen Monate ersetzt.</summary>
    public string ReminderMessage { get; set; } = "Erinnerung: Dein Beitrag für {month} ist noch offen.";
}
