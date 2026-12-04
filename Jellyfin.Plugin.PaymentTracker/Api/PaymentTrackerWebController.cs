using System;
using System.IO;
using System.Text;
using Jellyfin.Plugin.PaymentTracker.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.PaymentTracker.Api;

public sealed class DisplaySettingsDto
{
    public bool BannerEnabled { get; set; }
    public bool BlockPlayback { get; set; }
    public bool BlockExemptAdmins { get; set; }
    public string BlockMessage { get; set; } = string.Empty;
}

public sealed record MyBannerDto(bool Show, string Header, string Message, bool Blocked, string BlockMessage);

/// <summary>Endpunkte für das Banner im Web-Client, die Sperre und die Statusanzeige der Integration.</summary>
[ApiController]
[Route("PaymentTracker")]
[Authorize]
public class PaymentTrackerWebController : ControllerBase
{
    private const string Admin = "RequiresElevation";
    private readonly PaymentStore _store;

    public PaymentTrackerWebController(PaymentStore store)
    {
        _store = store;
    }

    /// <summary>Das Skript, das File Transformation in die index.html einträgt (ohne Anmeldung abrufbar, enthält keine Daten).</summary>
    [HttpGet("ClientScript")]
    [AllowAnonymous]
    public ActionResult ClientScript()
    {
        using var stream = typeof(Plugin).Assembly.GetManifestResourceStream(typeof(Plugin).Namespace + ".Web.client.js");
        if (stream is null)
        {
            return NotFound();
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        Response.Headers["Cache-Control"] = "public, max-age=300";
        return Content(reader.ReadToEnd(), "text/javascript; charset=utf-8");
    }

    /// <summary>Banner-Daten des angemeldeten Nutzers (nie Daten anderer).</summary>
    [HttpGet("MyBanner")]
    public ActionResult<MyBannerDto> MyBanner()
    {
        if (!Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value, out var id))
        {
            return Unauthorized();
        }

        var cfg = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var months = _store.GetOverdueMonths(id, DateOnly.FromDateTime(DateTime.Now), cfg.ReminderDaysAfterDue);
        if (months.Count == 0)
        {
            return Ok(new MyBannerDto(false, string.Empty, string.Empty, false, string.Empty));
        }

        var blocked = cfg.BlockPlayback && !(cfg.BlockExemptAdmins && User.IsInRole("Administrator"));
        return Ok(new MyBannerDto(
            cfg.BannerEnabled || blocked,
            cfg.ReminderHeader,
            ReminderService.BuildMessage(cfg, months),
            blocked,
            cfg.BlockMessage));
    }

    [HttpGet("Integration")]
    [Authorize(Policy = Admin)]
    public ActionResult<IntegrationStatus> GetIntegration() => Ok(FileTransformationIntegration.Status);

    [HttpGet("Settings/Display")]
    [Authorize(Policy = Admin)]
    public ActionResult<DisplaySettingsDto> GetDisplaySettings()
    {
        var c = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        return Ok(new DisplaySettingsDto
        {
            BannerEnabled = c.BannerEnabled,
            BlockPlayback = c.BlockPlayback,
            BlockExemptAdmins = c.BlockExemptAdmins,
            BlockMessage = c.BlockMessage
        });
    }

    [HttpPut("Settings/Display")]
    [Authorize(Policy = Admin)]
    public ActionResult PutDisplaySettings([FromBody] DisplaySettingsDto req)
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, "Plugin nicht geladen");
        }

        var c = plugin.Configuration;
        c.BannerEnabled = req.BannerEnabled;
        c.BlockPlayback = req.BlockPlayback;
        c.BlockExemptAdmins = req.BlockExemptAdmins;
        c.BlockMessage = string.IsNullOrWhiteSpace(req.BlockMessage)
            ? new PluginConfiguration().BlockMessage
            : req.BlockMessage.Trim();
        plugin.SaveConfiguration();
        return NoContent();
    }
}
