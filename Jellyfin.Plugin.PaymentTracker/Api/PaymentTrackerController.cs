using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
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

public sealed class SettingsDto
{
    public bool ReminderEnabled { get; set; }
    public int ReminderDaysAfterDue { get; set; }
    public int ReminderRepeatHours { get; set; }
    public string ReminderHeader { get; set; } = string.Empty;
    public string ReminderMessage { get; set; } = string.Empty;
}

public sealed record MyStatusDto(bool ShowReminder, List<string> Months, string Message);

[ApiController]
[Route("PaymentTracker")]
[Authorize]
public class PaymentTrackerController : ControllerBase
{
    private const string Admin = "RequiresElevation";
    private const int MaxImportBytes = 5 * 1024 * 1024;
    private static readonly Regex MonthRegex = new("^\\d{4}-(0[1-9]|1[0-2])$", RegexOptions.Compiled);
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    private readonly PaymentStore _store;
    private readonly IUserManager _users;
    private readonly ReminderService _reminders;

    public PaymentTrackerController(PaymentStore store, IUserManager users, ReminderService reminders)
    {
        _store = store;
        _users = users;
        _reminders = reminders;
    }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    private Dictionary<Guid, string> UserNames()
        => _users.GetUsers().ToDictionary(u => u.Id, u => u.Username);

    private static PluginConfiguration Cfg => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    private static string Money(decimal v) => v.ToString("0.00", De);

    private static string DateDe(DateOnly d) => d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    private FileContentResult Csv(string fileName, StringBuilder sb)
    {
        var body = Encoding.UTF8.GetBytes(sb.ToString());
        var bytes = new byte[body.Length + 3];
        bytes[0] = 0xEF;
        bytes[1] = 0xBB;
        bytes[2] = 0xBF;
        Buffer.BlockCopy(body, 0, bytes, 3, body.Length);
        return File(bytes, "text/csv; charset=utf-8", fileName);
    }

    // ---------------------------------------------------------------- Nutzer und Beiträge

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

    // ---------------------------------------------------------------- Monat und Jahr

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

    [HttpGet("Year/{year:int}")]
    [Authorize(Policy = Admin)]
    public ActionResult<YearOverview> GetYear([FromRoute] int year)
    {
        if (year is < 2000 or > 2100)
        {
            return BadRequest("Jahr ungültig");
        }

        var names = UserNames();
        var overview = _store.GetYear(year, Today);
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

    // ---------------------------------------------------------------- CSV-Export

    [HttpGet("Export/Payments")]
    [Authorize(Policy = Admin)]
    public ActionResult ExportPayments()
    {
        var names = UserNames();
        var plans = _store.GetMembers().ToDictionary(m => m.UserId, m => m.UserName);
        string Name(Guid id) => names.GetValueOrDefault(id, plans.GetValueOrDefault(id, id.ToString()));

        var sb = new StringBuilder();
        sb.Append(CsvTools.Line("Nutzer", "Monat", "Betrag", "Bezahlt", "Zahldatum", "Notiz"));
        foreach (var p in _store.GetPayments().OrderBy(p => p.Month, StringComparer.Ordinal)
                     .ThenBy(p => Name(p.UserId), StringComparer.OrdinalIgnoreCase))
        {
            sb.Append(CsvTools.Line(
                Name(p.UserId),
                p.Month,
                p.Amount.HasValue ? Money(p.Amount.Value) : string.Empty,
                p.Paid ? "ja" : "nein",
                p.PaidDate.HasValue ? DateDe(p.PaidDate.Value) : string.Empty,
                p.Note));
        }

        return Csv("zahlungen.csv", sb);
    }

    [HttpGet("Export/Year/{year:int}")]
    [Authorize(Policy = Admin)]
    public ActionResult ExportYear([FromRoute] int year)
    {
        if (year is < 2000 or > 2100)
        {
            return BadRequest("Jahr ungültig");
        }

        var names = UserNames();
        var overview = _store.GetYear(year, Today);
        var sb = new StringBuilder();
        var header = new List<string?> { "Nutzer" };
        for (var m = 1; m <= 12; m++)
        {
            header.Add(year.ToString("D4", CultureInfo.InvariantCulture) + "-" + m.ToString("D2", CultureInfo.InvariantCulture));
        }

        sb.Append(CsvTools.Line(header.ToArray()));
        foreach (var row in overview.Rows)
        {
            var cells = new List<string?> { names.GetValueOrDefault(row.UserId, row.UserName) };
            foreach (var c in row.Cells)
            {
                cells.Add(c.Status switch
                {
                    "paid" => c.PaidDate.HasValue ? DateDe(c.PaidDate.Value) : "ja",
                    "exempt" => "befreit",
                    _ => string.Empty
                });
            }

            sb.Append(CsvTools.Line(cells.ToArray()));
        }

        return Csv("jahresmatrix-" + year.ToString(CultureInfo.InvariantCulture) + ".csv", sb);
    }

    [HttpGet("Export/Members")]
    [Authorize(Policy = Admin)]
    public ActionResult ExportMembers()
    {
        var names = UserNames();
        var sb = new StringBuilder();
        sb.Append(CsvTools.Line("Nutzer", "Betrag", "Fällig am (Tag)", "Ab Monat", "Bis Monat", "Befreit", "Notiz"));
        foreach (var m in _store.GetMembers())
        {
            sb.Append(CsvTools.Line(
                names.GetValueOrDefault(m.UserId, m.UserName),
                Money(m.Amount),
                m.DueDay.ToString(CultureInfo.InvariantCulture),
                m.StartMonth,
                m.EndMonth,
                m.Exempt ? "ja" : "nein",
                m.Note));
        }

        return Csv("beitraege.csv", sb);
    }

    // ---------------------------------------------------------------- CSV-Import

    /// <summary>Body: die CSV-Datei. dryRun=true prüft nur, dryRun=false speichert.</summary>
    [HttpPost("Import/Payments")]
    [Authorize(Policy = Admin)]
    public async Task<ActionResult<ImportResult>> ImportPayments([FromQuery] bool dryRun = true)
    {
        using var ms = new MemoryStream();
        await Request.Body.CopyToAsync(ms).ConfigureAwait(false);
        if (ms.Length > MaxImportBytes)
        {
            return BadRequest("Datei zu groß (max. 5 MB)");
        }

        var bytes = ms.ToArray();
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            text = Encoding.Latin1.GetString(bytes);
        }

        var byName = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in UserNames())
        {
            byName[kv.Value] = kv.Key;
        }

        var result = CsvImport.Parse(text, byName, out var records);
        result.DryRun = dryRun;
        if (!dryRun && records.Count > 0)
        {
            _store.SetPayments(records);
        }

        return Ok(result);
    }

    // ---------------------------------------------------------------- Einstellungen und Erinnerungen

    [HttpGet("Settings")]
    [Authorize(Policy = Admin)]
    public ActionResult<SettingsDto> GetSettings()
    {
        var c = Cfg;
        return Ok(new SettingsDto
        {
            ReminderEnabled = c.ReminderEnabled,
            ReminderDaysAfterDue = c.ReminderDaysAfterDue,
            ReminderRepeatHours = c.ReminderRepeatHours,
            ReminderHeader = c.ReminderHeader,
            ReminderMessage = c.ReminderMessage
        });
    }

    [HttpPut("Settings")]
    [Authorize(Policy = Admin)]
    public ActionResult PutSettings([FromBody] SettingsDto req)
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, "Plugin nicht geladen");
        }

        if (req.ReminderDaysAfterDue is < 0 or > 90 || req.ReminderRepeatHours is < 1 or > 720)
        {
            return BadRequest("Tage (0 bis 90) oder Wiederholung (1 bis 720 Stunden) ungültig");
        }

        var c = plugin.Configuration;
        c.ReminderEnabled = req.ReminderEnabled;
        c.ReminderDaysAfterDue = req.ReminderDaysAfterDue;
        c.ReminderRepeatHours = req.ReminderRepeatHours;
        c.ReminderHeader = string.IsNullOrWhiteSpace(req.ReminderHeader) ? "Zahlungserinnerung" : req.ReminderHeader.Trim();
        c.ReminderMessage = string.IsNullOrWhiteSpace(req.ReminderMessage)
            ? "Erinnerung: Dein Beitrag für {month} ist noch offen."
            : req.ReminderMessage.Trim();
        plugin.SaveConfiguration();
        return NoContent();
    }

    /// <summary>Wer würde jetzt erinnert, und wie viele aktive Sitzungen hat er?</summary>
    [HttpGet("Reminders/Preview")]
    [Authorize(Policy = Admin)]
    public ActionResult<IEnumerable<ReminderPreviewRow>> ReminderPreview()
    {
        var names = UserNames();
        return Ok(_reminders.GetPreview()
            .Select(r => r with { UserName = names.GetValueOrDefault(r.UserId, r.UserName) }).ToList());
    }

    /// <summary>Sofort erinnern (ignoriert Schalter und Wiederholungsabstand).</summary>
    [HttpPost("Reminders/Run")]
    [Authorize(Policy = Admin)]
    public async Task<ActionResult<ReminderRunResult>> RunReminders()
        => Ok(await _reminders.RunOnceAsync(true, HttpContext.RequestAborted).ConfigureAwait(false));

    // ---------------------------------------------------------------- Eigener Status

    /// <summary>Eigener Status des angemeldeten Nutzers (nie Daten anderer).</summary>
    [HttpGet("MyStatus")]
    public ActionResult<MyStatusDto> MyStatus()
    {
        if (!Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value, out var id))
        {
            return Unauthorized();
        }

        var cfg = Cfg;
        var months = _store.GetOverdueMonths(id, Today, cfg.ReminderDaysAfterDue);
        var message = months.Count == 0 ? string.Empty : ReminderService.BuildMessage(cfg, months);
        return Ok(new MyStatusDto(months.Count > 0, months, message));
    }
}
