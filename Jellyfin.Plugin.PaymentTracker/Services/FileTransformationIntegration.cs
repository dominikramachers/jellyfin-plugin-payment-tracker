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

    /// <summary>Wird von File Transformation aufgerufen: fügt das Skript vor &lt;/body&gt; ein.</summary>
    /// <remarks>
    /// File Transformation übergibt ein JObject aus einem anderen AssemblyLoadContext. Daher kann es nicht
    /// direkt referenziert werden; der JSON-Text wird über ToString() gelesen und mit System.Text.Json geparst.
    /// Bei einem Fehler wird eine Ausnahme geworfen, damit File Transformation ab 3.x sicher die Originaldatei ausliefert.
    /// </remarks>
    public static string TransformIndexHtml(object payload)
    {
        var contents = ExtractContents(payload);

        if (contents.Contains("PaymentTracker/ClientScript", StringComparison.Ordinal))
        {
            return contents;
        }

        var version = typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "0";
        var tag = "<script src=\"../PaymentTracker/ClientScript?v=" + version + "\" defer></script>";
        var idx = contents.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        return idx < 0 ? contents : contents.Insert(idx, tag);
    }

    private static string ExtractContents(object payload)
    {
        if (payload is null)
        {
            throw new InvalidOperationException("File Transformation hat kein Callback-Payload übergeben.");
        }

        if (payload is string text)
        {
            return ExtractContentsFromText(text);
        }

        // Der dokumentierte Callback erhält ein Objekt im Format { "contents": "..." }. Bei Newtonsoft JObject
        // aus einem fremden Load Context liefert ToString() genau diesen JSON-Text.
        var json = payload.ToString();
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                return ExtractContentsFromJson(json);
            }
            catch (JsonException)
            {
                // Einige Callback-Implementierungen liefern den Inhalt direkt als Text. Das ist nur dann gültig,
                // wenn er tatsächlich wie HTML aussieht.
                if (json.Contains("<html", StringComparison.OrdinalIgnoreCase))
                {
                    return json;
                }
            }
        }

        throw new InvalidOperationException("Der HTML-Inhalt konnte aus dem File-Transformation-Payload nicht gelesen werden.");
    }

    private static string ExtractContentsFromText(string text)
    {
        try
        {
            return ExtractContentsFromJson(text);
        }
        catch (JsonException)
        {
            if (text.Contains("<html", StringComparison.OrdinalIgnoreCase))
            {
                return text;
            }

            throw new InvalidOperationException("Der Text-Callback von File Transformation enthält kein JSON und kein HTML.");
        }
    }

    private static string ExtractContentsFromJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("contents", out var contents) ||
            contents.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException("Im File-Transformation-Payload fehlt das Feld 'contents'.");
        }

        var html = contents.GetString();
        if (string.IsNullOrWhiteSpace(html))
        {
            throw new InvalidOperationException("Das Feld 'contents' im File-Transformation-Payload ist leer.");
        }

        return html;
    }
}
