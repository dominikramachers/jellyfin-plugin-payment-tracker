using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.PaymentTracker;

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Erinnerungen automatisch senden.</summary>
    public bool ReminderEnabled { get; set; } = true;

    /// <summary>Tage nach Fälligkeit, ab denen der Hinweis erscheint.</summary>
    public int ReminderDaysAfterDue { get; set; } = 5;

    /// <summary>Mindestabstand in Stunden, bevor dieselbe Sitzung erneut erinnert wird.</summary>
    public int ReminderRepeatHours { get; set; } = 24;

    /// <summary>Überschrift des Hinweises.</summary>
    public string ReminderHeader { get; set; } = "Zahlungserinnerung";

    /// <summary>Hinweistext, {month} wird durch die offenen Monate ersetzt.</summary>
    public string ReminderMessage { get; set; } = "Erinnerung: Dein Beitrag für {month} ist noch offen.";

    /// <summary>Hinweis-Kasten im Web-Client einblenden (braucht das Plugin File Transformation).</summary>
    public bool BannerEnabled { get; set; } = true;

    /// <summary>Wiedergabe serverseitig sperren, solange ein Hinweis besteht.</summary>
    public bool BlockPlayback { get; set; }

    /// <summary>Administratoren nie sperren.</summary>
    public bool BlockExemptAdmins { get; set; } = true;

    /// <summary>Text, der bei gesperrter Wiedergabe angezeigt wird.</summary>
    public string BlockMessage { get; set; } = "Die Wiedergabe ist gesperrt, bis der offene Beitrag beglichen ist.";
}
