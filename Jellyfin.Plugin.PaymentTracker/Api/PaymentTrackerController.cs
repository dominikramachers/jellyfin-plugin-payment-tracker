using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.PaymentTracker.Model;
using Jellyfin.Plugin.PaymentTracker.Services;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.PaymentTracker.Api;

public sealed record UserInfo(Guid Id, string Name);

public sealed class MemberRequest
{
    public decimal Amount { get; set; }
    public int DueDay { get; set; } = 1;
    public string? StartMonth { get; set; }
    public string? EndMonth { get; set; }
    public bool Exempt { get; set; }
    public string? Note { get; set; }
}

public sealed class PaymentRequest
{
    public bool Paid { get; set; }
    /// <summary>yyyy-MM-dd oder leer.</summary>
    public string? PaidDate { get; set; }
    public decimal? Amount { get; set; }
    public string? Note { get; set; }
}

public sealed record MyStatusDto(bool ShowReminder, List<string> Months, string Message);

[ApiController]
[Route("PaymentTracker")]
[Authorize]
public class PaymentTrackerController : ControllerBase
{
    private const string Admin = "RequiresElevation";
    private static readonly Regex MonthRegex = new("^\\d{4}-(0[1-9]|1[0-2])$", RegexOptions.Compiled);

    private readonly PaymentStore _store;
    private readonly IUserManager _users;

    public PaymentTrackerController(PaymentStore store, IUserManager users)
    {
        _store = store;
        _users = users;
    }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    private Dictionary<Guid, string> UserNames()
        => _users.GetUsers().ToDictionary(u => u.Id, u => u.Username);

    [HttpGet("Users")]
    [Authorize(Policy = Admin)]
    public ActionResult<IEnumerable<UserInfo>> GetUsers()
        => Ok(UserNames().Select(kv => new UserInfo(kv.Key, kv.Value))
            .OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ToList());

    [HttpGet("Members")]
    [Authorize(Policy = Admin)]
    public ActionResult<IEnumerable<MemberPlan>> GetMembers()
    {
        var names = UserNames();
        return Ok(_store.GetMembers()
            .Select(m => m with { UserName = names.GetValueOrDefault(m.UserId, m.UserName) }).ToList());
    }

    [HttpPut("Members/{userId}")]
    [Authorize(Policy = Admin)]
    public ActionResult PutMember([FromRoute] Guid userId, [FromBody] MemberRequest req)
    {
        var names = UserNames();
        if (!names.TryGetValue(userId, out var name))
        {
            return NotFound("Nutzer unbekannt");
        }

        var start = req.StartMonth ?? string.Empty;
        if (!MonthRegex.IsMatch(start) || (!string.IsNullOrEmpty(req.EndMonth) && !MonthRegex.IsMatch(req.EndMonth)))
        {
            return BadRequest("Monat muss yyyy-MM sein");
        }

        if (req.Amount < 0 || req.DueDay is < 1 or > 31)
        {
            return BadRequest("Betrag oder Fälligkeitstag ungültig");
        }

        _store.UpsertMember(new MemberPlan
        {
            UserId = userId,
            UserName = name,
            Amount = req.Amount,
            DueDay = req.DueDay,
            StartMonth = start,
            EndMonth = string.IsNullOrEmpty(req.EndMonth) ? null : req.EndMonth,
            Exempt = req.Exempt,
            Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim()
        });
        return NoContent();
    }

    [HttpDelete("Members/{userId}")]
    [Authorize(Policy = Admin)]
    public ActionResult DeleteMember([FromRoute] Guid userId)
        => _store.RemoveMember(userId) ? NoContent() : NotFound();

    [HttpGet("Month/{month}")]
    [Authorize(Policy = Admin)]
    public ActionResult<MonthOverview> GetMonth([FromRoute] string month)
    {
        if (!MonthRegex.IsMatch(month))
        {
            return BadRequest("Monat muss yyyy-MM sein");
        }

        var names = UserNames();
        var overview = _store.GetMonth(month, Today);
        return Ok(overview with
        {
            Rows = overview.Rows.Select(r => r with { UserName = names.GetValueOrDefault(r.UserId, r.UserName) }).ToList()
        });
    }

    [HttpPut("Payments/{userId}/{month}")]
    [Authorize(Policy = Admin)]
    public ActionResult PutPayment([FromRoute] Guid userId, [FromRoute] string month, [FromBody] PaymentRequest req)
    {
        if (!MonthRegex.IsMatch(month))
        {
            return BadRequest("Monat muss yyyy-MM sein");
        }

        DateOnly? date = null;
        if (!string.IsNullOrWhiteSpace(req.PaidDate))
        {
            if (!DateOnly.TryParseExact(req.PaidDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            {
                return BadRequest("Datum muss yyyy-MM-dd sein");
            }

            date = d;
        }

        _store.SetPayment(userId, month, req.Paid, date, req.Amount, req.Note, Today);
        return NoContent();
    }

    /// <summary>Eigener Status des angemeldeten Nutzers (nie Daten anderer).</summary>
    [HttpGet("MyStatus")]
    public ActionResult<MyStatusDto> MyStatus()
    {
        if (!Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value, out var id))
        {
            return Unauthorized();
        }

        var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var months = _store.GetOverdueMonths(id, Today, cfg.ReminderDaysAfterDue);
        var de = CultureInfo.GetCultureInfo("de-DE");
        var label = string.Join(", ", months.Select(m =>
            DateOnly.ParseExact(m + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("MMMM yyyy", de)));
        var message = months.Count == 0 ? string.Empty : cfg.ReminderMessage.Replace("{month}", label, StringComparison.Ordinal);
        return Ok(new MyStatusDto(months.Count > 0, months, message));
    }
}
