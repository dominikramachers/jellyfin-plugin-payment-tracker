using System;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PaymentTracker.Services;

/// <summary>Zustand der Anbindung an das Plugin File Transformation.</summary>
public sealed record IntegrationStatus(bool Detected, string? Version, bool Registered, string? Error);

/// <summary>
/// Trägt über das Plugin File Transformation (per Reflection, es lässt sich nicht direkt referenzieren)
/// das Banner-Skript in die index.html des Web-Clients ein.
/// </summary>
public sealed class FileTransformationIntegration : BackgroundService
{
    private static IntegrationStatus _status = new(false, null, false, null);
    private readonly ILogger<FileTransformationIntegration> _logger;

    public FileTransformationIntegration(ILogger<FileTransformationIntegration> logger)
    {
        _logger = logger;
    }

    public static IntegrationStatus Status => _status;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Mehrere Versuche, falls File Transformation seine Registrierung erst kurz nach dem Start bereit hat.
        foreach (var delay in new[] { 0, 10, 30, 60 })
        {
            try
            {
                if (delay > 0)
                {
                    await Task.Delay(TimeSpan.FromSeconds(delay), stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }

            TryRegister();
            if (_status.Registered || !_status.Detected)
            {
                return;
            }
        }
    }

    private void TryRegister()
    {
        try
        {
            var asm = AssemblyLoadContext.All
                .SelectMany(c => c.Assemblies)
                .FirstOrDefault(a => a.FullName?.Contains(".FileTransformation", StringComparison.Ordinal) ?? false);
            if (asm is null)
            {
                _status = new IntegrationStatus(false, null, false, null);
                _logger.LogInformation("Payment Tracker: File Transformation nicht installiert, kein Banner im Web-Client");
                return;
            }

            var version = asm.GetName().Version?.ToString();
            var type = asm.GetType("Jellyfin.Plugin.FileTransformation.PluginInterface");
            var method = type?.GetMethod("RegisterTransformation");
            if (method is null)
            {
                _status = new IntegrationStatus(true, version, false, "RegisterTransformation nicht gefunden (inkompatible Version?)");
                _logger.LogWarning("Payment Tracker: File Transformation {Version} hat keine Methode RegisterTransformation", version);
                return;
            }

            var json = JsonSerializer.Serialize(new
            {
                id = Plugin.PluginGuid,
                fileNamePattern = "index.html",
                callbackAssembly = typeof(FileTransformationIntegration).Assembly.FullName,
                callbackClass = typeof(FileTransformationIntegration).FullName,
                callbackMethod = nameof(TransformIndexHtml)
            });

            // File Transformation erwartet ein JObject (Newtonsoft). Ohne eigene Referenz darauf: über Parse des Parametertyps bauen.
            var paramType = method.GetParameters()[0].ParameterType;
            var parse = paramType == typeof(string) ? null : paramType.GetMethod("Parse", new[] { typeof(string) });
            var arg = parse is not null ? parse.Invoke(null, new object[] { json })! : json;
            method.Invoke(null, new[] { arg });

            _status = new IntegrationStatus(true, version, true, null);
            _logger.LogInformation("Payment Tracker: Banner-Skript bei File Transformation {Version} registriert", version);
        }
        catch (Exception ex)
        {
            var msg = (ex as TargetInvocationException)?.InnerException?.Message ?? ex.Message;
            var detected = _status.Detected || AssemblyLoadContext.All.SelectMany(c => c.Assemblies)
                .Any(a => a.FullName?.Contains(".FileTransformation", StringComparison.Ordinal) ?? false);
            _status = new IntegrationStatus(detected, _status.Version, false, msg);
            _logger.LogWarning(ex, "Payment Tracker: Registrierung bei File Transformation fehlgeschlagen");
        }
    }

    /// <summary>Wird von File Transformation aufgerufen: fügt das Skript vor &lt;/body&gt; ein. Liefert nie eine leere Seite.</summary>
    public static string TransformIndexHtml(object payload)
    {
        string? contents = null;
        try
        {
            // Eigenschaftsname je nach Version "Contents" oder "contents": Groß-/Kleinschreibung ignorieren.
            var prop = payload?.GetType().GetProperty(
                "contents",
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            contents = prop?.GetValue(payload)?.ToString();

            if (string.IsNullOrEmpty(contents))
            {
                // Notfall: erste Text-Eigenschaft mit HTML-Inhalt nehmen.
                contents = payload?.GetType().GetProperties()
                    .Where(p => p.PropertyType == typeof(string))
                    .Select(p => p.GetValue(payload) as string)
                    .FirstOrDefault(s => !string.IsNullOrEmpty(s) && s.Contains("<html", StringComparison.OrdinalIgnoreCase));
            }

            if (string.IsNullOrEmpty(contents))
            {
                return string.Empty;
            }

            if (contents.Contains("PaymentTracker/ClientScript", StringComparison.Ordinal))
            {
                return contents;
            }

            var version = typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "0";
            var tag = "<script src=\"../PaymentTracker/ClientScript?v=" + version + "\" defer></script>";
            var idx = contents.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
            return idx < 0 ? contents : contents.Insert(idx, tag);
        }
        catch
        {
            return contents ?? string.Empty;
        }
    }
}
