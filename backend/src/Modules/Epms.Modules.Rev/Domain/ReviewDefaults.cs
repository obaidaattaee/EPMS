namespace Epms.Modules.Rev.Domain;

/// <summary>
/// The only place M13 keeps numbers (DoD grep test): fallbacks when a tenant has no rule, and the fixed windows of the Reviews page KPIs.
/// Reminder offsets and the escalation delay always come from the tenant's M02 reminder rules (SDC-08), never from here.
/// </summary>
public static class ReviewDefaults
{
    /// <summary>Archive retired/superseded versions after this many months when the type has no rule (D-M13-3).</summary>
    public const int ArchiveAfterMonths = 24;
    /// <summary>Months in a year: retention years (M02) become purge months.</summary>
    public const int MonthsPerYear = 12;
    /// <summary>Working days to complete an ownership transfer (BR-12).</summary>
    public const int TransferWorkingDays = 5;
    /// <summary>KPI tiles "Due in 30 days" and "Due in 90 days" (REV-04, mockup reviews.html).</summary>
    public const int KpiSoonDays = 30, KpiLaterDays = 90;
    /// <summary>The list shows overdue rows and the next 120 days by default.</summary>
    public const int ListWindowDays = 120;
    /// <summary>Bulk "Remind owners": at most this many cycles per call; each owner at most once per day.</summary>
    public const int RemindMaxCycles = 200;
    public static readonly TimeSpan RemindCooldown = TimeSpan.FromHours(24);
    /// <summary>The on-time KPI and its sparkline cover the last 12 months.</summary>
    public const int OnTimeMonths = 12;
    /// <summary>Frequencies a person may pick (months); "custom" accepts 1..120.</summary>
    public const int MaxFrequencyMonths = 120;
    public const int NotesMax = 2000;
    /// <summary>My Tasks shows a review as "due soon" this many days before its date.</summary>
    public const int TaskDueSoonDays = 7;
    /// <summary>Legal holds KPI "Purges skipped": the last 30 days (mockup legal-holds.html).</summary>
    public static readonly TimeSpan HoldSkippedWindow = TimeSpan.FromDays(KpiSoonDays);
}
