using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Jellyfin.Plugin.PaymentTracker.Model;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.PaymentTracker.Services;

/// <summary>Speichert alle Daten in einer JSON-Datei (DataPath/payment-tracker/data.json).</summary>
public sealed class PaymentStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly object _lock = new();
    private readonly string _file;
    private readonly IUserManager _users;
    private PaymentData _data;

    public PaymentStore(IApplicationPaths paths, IUserManager users)
    {
        _users = users;
        var dir = Path.Combine(paths.DataPath, "payment-tracker");
        Directory.CreateDirectory(dir);
        _file = Path.Combine(dir, "data.json");
        _data = Load();
    }

    public static bool TryParseMonth(string? month, out DateOnly first)
    {
        first = default;
        return month is { Length: 7 }
            && DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out first);
    }

    public static DateOnly DueDate(DateOnly first, int dueDay)
    {
        var day = Math.Clamp(dueDay, 1, DateTime.DaysInMonth(first.Year, first.Month));
        return first.AddDays(day - 1);
    }

    public IReadOnlyList<MemberPlan> GetMembers()
    {
        lock (_lock)
        {
            return _data.Members.OrderBy(m => m.UserName, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public IReadOnlyList<PaymentRecord> GetPayments()
    {
        lock (_lock)
        {
            return _data.Payments.Select(p => p with { }).ToList();
        }
    }

    public void UpsertMember(MemberPlan plan)
    {
        lock (_lock)
        {
            _data.Members.RemoveAll(m => m.UserId == plan.UserId);
            _data.Members.Add(plan);
            Save();
        }
    }

    /// <summary>Entfernt die Beitragsvereinbarung; bisherige Zahlungen bleiben erhalten.</summary>
    public bool RemoveMember(Guid userId)
    {
        lock (_lock)
        {
            var removed = _data.Members.RemoveAll(m => m.UserId == userId) > 0;
            if (removed)
            {
                Save();
            }

            return removed;
        }
    }

    public void SetPayment(Guid userId, string month, bool paid, DateOnly? paidDate, decimal? amount, string? note, DateOnly today)
    {
        lock (_lock)
        {
            var rec = _data.Payments.FirstOrDefault(p => p.UserId == userId && p.Month == month);
            if (rec is null)
            {
                rec = new PaymentRecord { UserId = userId, Month = month };
                _data.Payments.Add(rec);
            }

            rec.Paid = paid;
            rec.PaidDate = paid ? (paidDate ?? rec.PaidDate ?? today) : null;
            rec.Amount = amount;
            rec.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
            Save();
        }
    }

    /// <summary>
    /// Übernimmt mehrere Zahlungen auf einmal (Import). Ein Bezahlt-Eintrag ohne Datum behält ein vorhandenes Datum.
    /// Nutzer ohne Beitragsvereinbarung bekommen automatisch eine (Betrag = häufigster importierter Betrag,
    /// Fälligkeit am 1., Beginn = frühester importierter Monat), sonst würden sie in der Übersicht nicht erscheinen.
    /// </summary>
    public int SetPayments(IEnumerable<PaymentRecord> records)
    {
        lock (_lock)
        {
            var list = records.ToList();
            var count = 0;
            foreach (var r in list)
            {
                var ex = _data.Payments.FirstOrDefault(p => p.UserId == r.UserId && p.Month == r.Month);
                if (ex is null)
                {
                    _data.Payments.Add(r with { });
                }
                else
                {
                    ex.Paid = r.Paid;
                    ex.PaidDate = r.Paid ? (r.PaidDate ?? ex.PaidDate) : null;
                    ex.Amount = r.Amount ?? ex.Amount;
                    ex.Note = r.Note ?? ex.Note;
                    ex.Source = r.Source;
                }

                count++;
            }

            EnsureMembers(list);

            if (count > 0)
            {
                Save();
            }

            return count;
        }
    }

    private void EnsureMembers(List<PaymentRecord> records)
    {
        var names = _users.GetUsers().ToDictionary(u => u.Id, u => u.Username);
        foreach (var g in records.GroupBy(r => r.UserId))
        {
            if (_data.Members.Any(m => m.UserId == g.Key))
            {
                continue;
            }

            var amount = g.Where(r => r.Amount.HasValue && r.Amount.Value > 0)
                .Select(r => r.Amount!.Value)
                .GroupBy(a => a)
                .OrderByDescending(x => x.Count())
                .Select(x => x.Key)
                .FirstOrDefault();
            var start = g.Select(r => r.Month).OrderBy(x => x, StringComparer.Ordinal).First();
            _data.Members.Add(new MemberPlan
            {
                UserId = g.Key,
                UserName = names.GetValueOrDefault(g.Key, g.Key.ToString()),
                Amount = amount,
                DueDay = 1,
                StartMonth = start,
                Note = "Per Import angelegt"
            });
        }
    }

    public MonthOverview GetMonth(string month, DateOnly today)
    {
        if (!TryParseMonth(month, out var first))
        {
            throw new ArgumentException("Ungültiger Monat", nameof(month));
        }

        lock (_lock)
        {
            var rows = _data.Members
                .Where(m => IsActive(m, month))
                .Select(m => BuildRow(m, month, first, today))
                .OrderBy(r => r.UserName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var payable = rows.Where(r => r.Status != "exempt").ToList();
            return new MonthOverview
            {
                Month = month,
                Rows = rows,
                Expected = payable.Sum(r => r.Amount),
                Received = payable.Where(r => r.Paid).Sum(r => r.PaidAmount ?? r.Amount),
                Open = payable.Where(r => !r.Paid).Sum(r => r.Amount)
            };
        }
    }

    /// <summary>Jahresmatrix: je Nutzer mit Beitragsvereinbarung die zwölf Monate.</summary>
    public YearOverview GetYear(int year, DateOnly today)
    {
        lock (_lock)
        {
            var rows = new List<YearRow>();
            decimal expected = 0;
            decimal received = 0;
            foreach (var m in _data.Members.OrderBy(x => x.UserName, StringComparer.OrdinalIgnoreCase))
            {
                var cells = new List<YearCell>();
                for (var mo = 1; mo <= 12; mo++)
                {
                    var first = new DateOnly(year, mo, 1);
                    var month = first.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                    if (!IsActive(m, month))
                    {
                        cells.Add(new YearCell { Month = month, Status = "none" });
                        continue;
                    }

                    var row = BuildRow(m, month, first, today);
                    cells.Add(new YearCell
                    {
                        Month = month,
                        Status = row.Status,
                        Paid = row.Paid,
                        PaidAmount = row.PaidAmount,
                        PaidDate = row.PaidDate,
                        Note = row.Note
                    });
                    if (row.Status != "exempt")
                    {
                        expected += row.Amount;
                        if (row.Paid)
                        {
                            received += row.PaidAmount ?? row.Amount;
                        }
                    }
                }

                rows.Add(new YearRow { UserId = m.UserId, UserName = m.UserName, Amount = m.Amount, Cells = cells });
            }

            return new YearOverview { Year = year, Rows = rows, Expected = expected, Received = received };
        }
    }

    /// <summary>Monate (letzte 12), deren Zahlung offen ist und deren Frist plus Karenz abgelaufen ist.</summary>
    public List<string> GetOverdueMonths(Guid userId, DateOnly today, int graceDays)
    {
        var result = new List<string>();
        lock (_lock)
        {
            var plan = _data.Members.FirstOrDefault(m => m.UserId == userId);
            if (plan is null || plan.Exempt)
            {
                return result;
            }

            for (var i = 11; i >= 0; i--)
            {
                var first = new DateOnly(today.Year, today.Month, 1).AddMonths(-i);
                var month = first.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                if (!IsActive(plan, month))
                {
                    continue;
                }

                var paid = _data.Payments.Any(p => p.UserId == userId && p.Month == month && p.Paid);
                if (!paid && today >= DueDate(first, plan.DueDay).AddDays(graceDays))
                {
                    result.Add(month);
                }
            }
        }

        return result;
    }

    private static bool IsActive(MemberPlan m, string month)
        => string.CompareOrdinal(m.StartMonth, month) <= 0
           && (string.IsNullOrEmpty(m.EndMonth) || string.CompareOrdinal(m.EndMonth, month) >= 0);

    private MonthRow BuildRow(MemberPlan m, string month, DateOnly first, DateOnly today)
    {
        var pay = _data.Payments.FirstOrDefault(p => p.UserId == m.UserId && p.Month == month);
        var due = DueDate(first, m.DueDay);
        var paid = pay?.Paid == true;
        var status = m.Exempt ? "exempt" : paid ? "paid" : today > due ? "overdue" : "open";
        return new MonthRow
        {
            UserId = m.UserId,
            UserName = m.UserName,
            Amount = m.Amount,
            DueDate = due,
            Status = status,
            DaysOverdue = status == "overdue" ? today.DayNumber - due.DayNumber : 0,
            Paid = paid,
            PaidDate = pay?.PaidDate,
            PaidAmount = pay?.Amount,
            Note = pay?.Note
        };
    }

    private PaymentData Load()
    {
        if (!File.Exists(_file))
        {
            return new PaymentData();
        }

        try
        {
            return JsonSerializer.Deserialize<PaymentData>(File.ReadAllText(_file), JsonOptions) ?? new PaymentData();
        }
        catch (JsonException)
        {
            File.Copy(_file, _file + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture));
            return new PaymentData();
        }
    }

    private void Save()
    {
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_data, JsonOptions));
        File.Move(tmp, _file, true);
    }
}
