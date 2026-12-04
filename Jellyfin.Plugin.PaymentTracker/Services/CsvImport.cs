using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.PaymentTracker.Model;

namespace Jellyfin.Plugin.PaymentTracker.Services;

/// <summary>
/// Liest Zahlungen aus CSV. Zwei Formate werden erkannt:
/// Jahresmatrix (Kopfzeile: Nutzer;2026-01;2026-02;...) und Listenformat (Spalten Nutzer;Monat;Bezahlt;Zahldatum;Betrag;Notiz).
/// </summary>
public static class CsvImport
{
    private enum CellKind { Ignore, Paid, Unknown }

    private static readonly HashSet<string> PaidTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "x", "✓", "✔", "ja", "j", "1", "true", "bezahlt", "paid", "y", "yes", "ok"
    };

    private static readonly HashSet<string> IgnoreTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        string.Empty, "0", "n", "nein", "no", "false", "offen", "open", "befreit", "-", "–", "—"
    };

    private static readonly string[] DateFormats = { "dd.MM.yyyy", "d.M.yyyy", "dd.MM.yy", "d.M.yy", "yyyy-MM-dd", "dd/MM/yyyy" };

    private static readonly Regex IsoMonth = new(@"^(\d{4})-(\d{1,2})$", RegexOptions.Compiled);
    private static readonly Regex NumMonth = new(@"^(\d{1,2})[./](\d{4})$", RegexOptions.Compiled);
    private static readonly Regex NameMonth = new(@"^([A-Za-zÄÖÜäöü]{3,})\.?\s*[-/']?\s*(\d{2}|\d{4})$", RegexOptions.Compiled);

    public static bool TryParseMonthLabel(string label, out string month)
    {
        month = string.Empty;
        var s = label.Trim();
        int y, m;
        var a = IsoMonth.Match(s);
        if (a.Success)
        {
            y = int.Parse(a.Groups[1].Value, CultureInfo.InvariantCulture);
            m = int.Parse(a.Groups[2].Value, CultureInfo.InvariantCulture);
        }
        else
        {
            var b = NumMonth.Match(s);
            if (b.Success)
            {
                m = int.Parse(b.Groups[1].Value, CultureInfo.InvariantCulture);
                y = int.Parse(b.Groups[2].Value, CultureInfo.InvariantCulture);
            }
            else
            {
                var c = NameMonth.Match(s);
                if (!c.Success)
                {
                    return false;
                }

                m = MonthFromName(c.Groups[1].Value);
                y = int.Parse(c.Groups[2].Value, CultureInfo.InvariantCulture);
                if (y < 100)
                {
                    y += 2000;
                }
            }
        }

        if (m < 1 || m > 12 || y < 2000 || y > 2100)
        {
            return false;
        }

        month = y.ToString("D4", CultureInfo.InvariantCulture) + "-" + m.ToString("D2", CultureInfo.InvariantCulture);
        return true;
    }

    private static int MonthFromName(string name)
    {
        var p = name.Length >= 3 ? name[..3].ToLowerInvariant() : name.ToLowerInvariant();
        return p switch
        {
            "jan" => 1,
            "feb" => 2,
            "mär" or "mar" => 3,
            "apr" => 4,
            "mai" or "may" => 5,
            "jun" => 6,
            "jul" => 7,
            "aug" => 8,
            "sep" => 9,
            "okt" or "oct" => 10,
            "nov" => 11,
            "dez" or "dec" => 12,
            _ => 0
        };
    }

    private static bool TryAmount(string s, out decimal amount)
    {
        var t = s.Replace("€", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace(',', '.');
        return decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out amount);
    }

    private static CellKind Classify(string cell, out DateOnly? date, out decimal? amount)
    {
        date = null;
        amount = null;
        if (IgnoreTokens.Contains(cell))
        {
            return CellKind.Ignore;
        }

        if (PaidTokens.Contains(cell))
        {
            return CellKind.Paid;
        }

        if (DateOnly.TryParseExact(cell, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        {
            date = d;
            return CellKind.Paid;
        }

        if (TryAmount(cell, out var a) && a > 1)
        {
            amount = a;
            return CellKind.Paid;
        }

        return CellKind.Unknown;
    }

    public static ImportResult Parse(string text, IReadOnlyDictionary<string, Guid> users, out List<PaymentRecord> records)
    {
        records = new List<PaymentRecord>();
        var result = new ImportResult();
        var map = new Dictionary<(Guid, string), PaymentRecord>();
        var unknownUsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Msg(string s)
        {
            if (result.Messages.Count < 50)
            {
                result.Messages.Add(s);
            }
        }

        text = text.TrimStart('﻿');
        var nl = text.IndexOf('\n', StringComparison.Ordinal);
        var delimiter = CsvTools.DetectDelimiter(nl < 0 ? text : text[..nl]);
        var table = CsvTools.Parse(text, delimiter);
        if (table.Count < 2)
        {
            Msg("Die Datei enthält keine Datenzeilen.");
            return result;
        }

        var header = table[0].Select(h => h.Trim()).ToList();
        var monthCols = new Dictionary<int, string>();
        for (var i = 1; i < header.Count; i++)
        {
            if (TryParseMonthLabel(header[i], out var mo))
            {
                monthCols[i] = mo;
            }
        }

        if (monthCols.Count > 0)
        {
            result.Format = "Jahresmatrix";
            for (var r = 1; r < table.Count; r++)
            {
                var row = table[r];
                var name = row[0].Trim();
                if (name.Length == 0)
                {
                    continue;
                }

                if (!users.TryGetValue(name, out var uid))
                {
                    if (unknownUsers.Add(name))
                    {
                        Msg($"Nutzer „{name}“ nicht in Jellyfin gefunden, Zeile übersprungen.");
                    }

                    result.Skipped++;
                    continue;
                }

                foreach (var (col, mon) in monthCols)
                {
                    var cell = col < row.Count ? row[col].Trim() : string.Empty;
                    var kind = Classify(cell, out var date, out var amount);
                    if (kind == CellKind.Paid)
                    {
                        map[(uid, mon)] = new PaymentRecord
                        {
                            UserId = uid,
                            Month = mon,
                            Paid = true,
                            PaidDate = date,
                            Amount = amount,
                            Source = "import"
                        };
                    }
                    else if (kind == CellKind.Unknown)
                    {
                        result.Skipped++;
                        Msg($"Unbekannter Wert „{cell}“ bei {name} / {mon}, übersprungen.");
                    }
                }
            }
        }
        else
        {
            int Col(params string[] names)
                => header.FindIndex(h => names.Any(n => string.Equals(h, n, StringComparison.OrdinalIgnoreCase)));

            var cUser = Col("nutzer", "user", "name", "benutzer", "username");
            var cMonth = Col("monat", "month");
            if (cUser < 0 || cMonth < 0)
            {
                Msg("Format nicht erkannt. Erwartet wird entweder eine Kopfzeile wie „Nutzer;2026-01;2026-02;…“ (Jahresmatrix) oder die Spalten „Nutzer“ und „Monat“ (Liste).");
                return result;
            }

            var cPaid = Col("bezahlt", "paid");
            var cDate = Col("zahldatum", "datum", "paiddate");
            var cAmount = Col("betrag", "amount");
            var cNote = Col("notiz", "note");
            result.Format = "Liste";

            string Get(List<string> row, int c) => c >= 0 && c < row.Count ? row[c].Trim() : string.Empty;

            for (var r = 1; r < table.Count; r++)
            {
                var row = table[r];
                var name = Get(row, cUser);
                if (name.Length == 0)
                {
                    continue;
                }

                if (!users.TryGetValue(name, out var uid))
                {
                    if (unknownUsers.Add(name))
                    {
                        Msg($"Nutzer „{name}“ nicht in Jellyfin gefunden, Zeilen übersprungen.");
                    }

                    result.Skipped++;
                    continue;
                }

                if (!TryParseMonthLabel(Get(row, cMonth), out var mon))
                {
                    result.Skipped++;
                    Msg($"Ungültiger Monat „{Get(row, cMonth)}“ bei {name}, übersprungen.");
                    continue;
                }

                var paid = cPaid >= 0 && PaidTokens.Contains(Get(row, cPaid));
                DateOnly? date = null;
                var dv = Get(row, cDate);
                if (dv.Length > 0 && DateOnly.TryParseExact(dv, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                {
                    date = d;
                    if (cPaid < 0)
                    {
                        paid = true;
                    }
                }

                decimal? amount = null;
                var av = Get(row, cAmount);
                if (av.Length > 0 && TryAmount(av, out var a))
                {
                    amount = a;
                }

                var note = Get(row, cNote);
                map[(uid, mon)] = new PaymentRecord
                {
                    UserId = uid,
                    Month = mon,
                    Paid = paid,
                    PaidDate = paid ? date : null,
                    Amount = amount,
                    Note = note.Length == 0 ? null : note,
                    Source = "import"
                };
            }
        }

        records = map.Values.ToList();
        result.Imported = records.Count;
        if (records.Count == 0 && result.Messages.Count == 0)
        {
            Msg("Keine Zahlungen gefunden.");
        }

        return result;
    }
}
