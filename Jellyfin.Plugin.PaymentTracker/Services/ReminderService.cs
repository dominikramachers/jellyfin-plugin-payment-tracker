using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.PaymentTracker.Model;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PaymentTracker.Services;

/// <summary>
/// Prüft regelmäßig, wer nach Ablauf der Karenzzeit noch nicht bezahlt hat, und schickt
/// den angemeldeten Sitzungen (Web und Apps) eine Nachricht. Jeder Nutzer sieht nur seinen eigenen Hinweis.
/// </summary>
public sealed class ReminderService : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(10);

    private readonly PaymentStore _store;
    private readonly ISessionManager _sessions;
    private readonly ILogger<ReminderService> _logger;
    private readonly ConcurrentDictionary<string, DateTime> _lastSent = new();

    public ReminderService(PaymentStore store, ISessionManager sessions, ILogger<ReminderService> logger)
    {
        _store = store;
        _sessions = sessions;
        _logger = logger;
    }

    public static string BuildMessage(PluginConfiguration cfg, IEnumerable<string> months)
    {
        var de = CultureInfo.GetCultureInfo("de-DE");
        var label = string.Join(", ", months.Select(m =>
            DateOnly.ParseExact(m + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("MMMM yyyy", de)));
        return cfg.ReminderMessage.Replace("{month}", label, StringComparison.Ordinal);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunOnceAsync(false, stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Zahlungserinnerung: Prüfung fehlgeschlagen");
                }

                await Task.Delay(CheckInterval, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Server wird beendet.
        }
    }

    private Dictionary<Guid, List<string>> OverdueByUser(PluginConfiguration cfg)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var result = new Dictionary<Guid, List<string>>();
        foreach (var m in _store.GetMembers())
        {
            var months = _store.GetOverdueMonths(m.UserId, today, cfg.ReminderDaysAfterDue);
            if (months.Count > 0)
            {
                result[m.UserId] = months;
            }
        }

        return result;
    }

    public List<ReminderPreviewRow> GetPreview()
    {
        var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var sessions = _sessions.Sessions.ToList();
        var rows = new List<ReminderPreviewRow>();
        foreach (var m in _store.GetMembers())
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            var months = _store.GetOverdueMonths(m.UserId, today, cfg.ReminderDaysAfterDue);
            if (months.Count == 0)
            {
                continue;
            }

            rows.Add(new ReminderPreviewRow
            {
                UserId = m.UserId,
                UserName = m.UserName,
                Months = months,
                ActiveSessions = sessions.Count(s => s.UserId == m.UserId && s.IsActive && s.SupportsRemoteControl)
            });
        }

        return rows;
    }

    /// <summary>Eine Prüfrunde. force = auch senden, wenn deaktiviert oder kürzlich schon gesendet.</summary>
    public async Task<ReminderRunResult> RunOnceAsync(bool force, CancellationToken ct)
    {
        var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var result = new ReminderRunResult();
        if (!cfg.ReminderEnabled && !force)
        {
            return result;
        }

        var overdue = OverdueByUser(cfg);
        result.Users = overdue.Count;
        if (overdue.Count == 0)
        {
            return result;
        }

        var repeat = TimeSpan.FromHours(Math.Max(1, cfg.ReminderRepeatHours));
        foreach (var s in _sessions.Sessions.ToList())
        {
            ct.ThrowIfCancellationRequested();
            if (!s.IsActive || !s.SupportsRemoteControl || !overdue.TryGetValue(s.UserId, out var months))
            {
                continue;
            }

            if (!force && _lastSent.TryGetValue(s.Id, out var last) && DateTime.UtcNow - last < repeat)
            {
                continue;
            }

            try
            {
                var command = new MessageCommand
                {
                    Header = string.IsNullOrWhiteSpace(cfg.ReminderHeader) ? "Zahlungserinnerung" : cfg.ReminderHeader,
                    Text = BuildMessage(cfg, months),
                    TimeoutMs = 30000
                };
                await _sessions.SendMessageCommand(s.Id, s.Id, command, ct).ConfigureAwait(false);
                _lastSent[s.Id] = DateTime.UtcNow;
                result.Sent++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result.Failed++;
                _logger.LogWarning(ex, "Zahlungserinnerung konnte nicht an Sitzung {Session} gesendet werden", s.Id);
            }
        }

        return result;
    }
}
