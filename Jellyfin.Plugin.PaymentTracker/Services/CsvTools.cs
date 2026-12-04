using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Jellyfin.Plugin.PaymentTracker.Services;

/// <summary>Kleine CSV-Hilfen (Trennzeichen ; , oder Tab, Anführungszeichen).</summary>
public static class CsvTools
{
    public static char DetectDelimiter(string line)
    {
        var semi = line.Count(c => c == ';');
        var comma = line.Count(c => c == ',');
        var tab = line.Count(c => c == '\t');
        if (tab > semi && tab >= comma)
        {
            return '\t';
        }

        return comma > semi ? ',' : ';';
    }

    public static List<List<string>> Parse(string text, char delimiter)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        sb.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            else if (c == '"')
            {
                inQuotes = true;
            }
            else if (c == delimiter)
            {
                row.Add(sb.ToString());
                sb.Clear();
            }
            else if (c == '\n')
            {
                row.Add(sb.ToString());
                sb.Clear();
                rows.Add(row);
                row = new List<string>();
            }
            else if (c != '\r')
            {
                sb.Append(c);
            }
        }

        if (sb.Length > 0 || row.Count > 0)
        {
            row.Add(sb.ToString());
            rows.Add(row);
        }

        return rows.Where(r => r.Any(x => !string.IsNullOrWhiteSpace(x))).ToList();
    }

    public static string Escape(string? value, char delimiter = ';')
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.IndexOfAny(new[] { delimiter, '"', '\n', '\r' }) >= 0
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;
    }

    public static string Line(params string?[] cells)
        => string.Join(';', cells.Select(c => Escape(c))) + "\r\n";
}
