using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.PaymentTracker.Model;

/// <summary>Beitragsvereinbarung eines Nutzers.</summary>
public sealed record MemberPlan
{
    public Guid UserId { get; set; }
    public string UserName { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public int DueDay { get; set; } = 1;
    /// <summary>Format yyyy-MM.</summary>
    public string StartMonth { get; set; } = string.Empty;
    public string? EndMonth { get; set; }
    public bool Exempt { get; set; }
    public string? Note { get; set; }
}

/// <summary>Zahlungseintrag für einen Monat.</summary>
public sealed record PaymentRecord
{
    public Guid UserId { get; set; }
    /// <summary>Format yyyy-MM.</summary>
    public string Month { get; set; } = string.Empty;
    public bool Paid { get; set; }
    public DateOnly? PaidDate { get; set; }
    public decimal? Amount { get; set; }
    public string? Note { get; set; }
    /// <summary>manual, import (später z. B. paypal, bank).</summary>
    public string Source { get; set; } = "manual";
}

public sealed class PaymentData
{
    public List<MemberPlan> Members { get; set; } = new();
    public List<PaymentRecord> Payments { get; set; } = new();
}

public sealed record MonthRow
{
    public Guid UserId { get; set; }
    public string UserName { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateOnly DueDate { get; set; }
    /// <summary>paid, open, overdue, exempt.</summary>
    public string Status { get; set; } = "open";
    public int DaysOverdue { get; set; }
    public bool Paid { get; set; }
    public DateOnly? PaidDate { get; set; }
    public decimal? PaidAmount { get; set; }
    public string? Note { get; set; }
}

public sealed record MonthOverview
{
    public string Month { get; set; } = string.Empty;
    public decimal Expected { get; set; }
    public decimal Received { get; set; }
    public decimal Open { get; set; }
    public List<MonthRow> Rows { get; set; } = new();
}

/// <summary>Ein Monat in der Jahresmatrix.</summary>
public sealed record YearCell
{
    public string Month { get; set; } = string.Empty;
    /// <summary>none (kein Beitrag), paid, open, overdue, exempt.</summary>
    public string Status { get; set; } = "none";
    public bool Paid { get; set; }
    public decimal? PaidAmount { get; set; }
    public string? Note { get; set; }
    public DateOnly? PaidDate { get; set; }
}

public sealed record YearRow
{
    public Guid UserId { get; set; }
    public string UserName { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public List<YearCell> Cells { get; set; } = new();
}

public sealed record YearOverview
{
    public int Year { get; set; }
    public decimal Expected { get; set; }
    public decimal Received { get; set; }
    public List<YearRow> Rows { get; set; } = new();
}

public sealed record ImportResult
{
    public bool DryRun { get; set; }
    public string Format { get; set; } = string.Empty;
    public int Imported { get; set; }
    public int Skipped { get; set; }
    public List<string> Messages { get; set; } = new();
}

public sealed record ReminderPreviewRow
{
    public Guid UserId { get; set; }
    public string UserName { get; set; } = string.Empty;
    public List<string> Months { get; set; } = new();
    public int ActiveSessions { get; set; }
}

public sealed record ReminderRunResult
{
    public int Users { get; set; }
    public int Sent { get; set; }
    public int Failed { get; set; }
}
