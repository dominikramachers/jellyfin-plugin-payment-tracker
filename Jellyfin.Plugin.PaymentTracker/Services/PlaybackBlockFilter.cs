using System;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.PaymentTracker.Services;

/// <summary>
/// Sperrt Wiedergabe-Anfragen (Streams, Abspielinfos, Downloads) für Nutzer mit offenem Hinweis.
/// Wirkt für Web und Apps, da es auf dem Server passiert. Nur aktiv, wenn BlockPlayback gesetzt ist.
/// </summary>
public sealed class PlaybackBlockFilter : IAsyncActionFilter
{
    private static readonly Regex PlaybackPath = new(
        @"^/(?:Videos|Audio)/|^/Items/[^/]+/(?:PlaybackInfo|Download|File)(?:/|$)|^/LiveTv/LiveStreamFiles/",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(20);
    private static readonly ConcurrentDictionary<Guid, (DateTime At, bool Blocked)> Cache = new();

    private readonly PaymentStore _store;

    public PlaybackBlockFilter(PaymentStore store)
    {
        _store = store;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var cfg = Plugin.Instance?.Configuration;
        var path = context.HttpContext.Request.Path.Value ?? string.Empty;
        if (cfg is null || !cfg.BlockPlayback || !PlaybackPath.IsMatch(path))
        {
            await next().ConfigureAwait(false);
            return;
        }

        var user = context.HttpContext.User;
        if ((cfg.BlockExemptAdmins && user.IsInRole("Administrator"))
            || !Guid.TryParse(user.FindFirst("Jellyfin-UserId")?.Value, out var id))
        {
            await next().ConfigureAwait(false);
            return;
        }

        if (IsBlocked(id, cfg))
        {
            context.Result = new ObjectResult(cfg.BlockMessage) { StatusCode = StatusCodes.Status403Forbidden };
            return;
        }

        await next().ConfigureAwait(false);
    }

    private bool IsBlocked(Guid id, PluginConfiguration cfg)
    {
        var now = DateTime.UtcNow;
        if (Cache.TryGetValue(id, out var hit) && now - hit.At < CacheFor)
        {
            return hit.Blocked;
        }

        var blocked = _store.GetOverdueMonths(id, DateOnly.FromDateTime(DateTime.Now), cfg.ReminderDaysAfterDue).Count > 0;
        Cache[id] = (now, blocked);
        return blocked;
    }
}
