using Epms.Kernel.Data;

namespace Epms.Modules.Rpt.Domain;

/// <summary>Compliance-index weights in whole percent; they must total 100 (RPT-01 configurable).</summary>
public sealed record IndexWeights(int Attestation, int Reviews, int Coverage, int Sla)
{
    public static readonly IndexWeights Default = new(40, 25, 25, 10);

    public bool IsValid => Attestation is >= 0 and <= 100 && Reviews is >= 0 and <= 100 && Coverage is >= 0 and <= 100 && Sla is >= 0 and <= 100
        && Attestation + Reviews + Coverage + Sla == 100;
}

/// <summary>The four index components in percent (0–100).</summary>
public sealed record IndexComponents(double Attestation, double Reviews, double Coverage, double Sla);

/// <summary>
/// index = w_att × attestationRate + w_rev × reviewsOnTimeRate + w_cov × coverageRate + w_sla × approvalSlaRate (weights in percent).
/// Rounded half away from zero, like the mockup's Math.round on positive values.
/// </summary>
public static class ComplianceIndex
{
    public static int Compute(IndexWeights w, IndexComponents c) =>
        (int)Math.Round((w.Attestation * c.Attestation + w.Reviews * c.Reviews + w.Coverage * c.Coverage + w.Sla * c.Sla) / 100.0, MidpointRounding.AwayFromZero);

    /// <summary>Whole percent of a ratio, 0 when the denominator is 0.</summary>
    public static int Pct(double numerator, double denominator) =>
        denominator <= 0 ? 0 : (int)Math.Round(numerator * 100.0 / denominator, MidpointRounding.AwayFromZero);

    /// <summary>Unrounded percent (used inside the index so the rounding happens once).</summary>
    public static double Rate(double numerator, double denominator) => denominator <= 0 ? 0 : numerator * 100.0 / denominator;
}

/// <summary>A reporting window [From, To) in UTC, built from tenant-local calendar boundaries (SDC-08).</summary>
public sealed record ReportPeriod(string Key, DateTimeOffset From, DateTimeOffset To)
{
    public static readonly string[] Keys = ["30d", "qtr", "ytd", "custom"];

    public TimeSpan Length => To - From;

    /// <summary>The window of the same length that ends where this one starts (trend "vs last period").</summary>
    public ReportPeriod Previous() => new(Key, From - Length, From);

    /// <summary>
    /// 30d = the last 30 days up to now; qtr = since the first day of the current calendar quarter (local); ytd = since 1 January local;
    /// custom = [from, to + 1 day) in local dates. Unknown keys are refused by the caller.
    /// </summary>
    public static ReportPeriod Resolve(string? key, DateOnly? from, DateOnly? to, TimeZoneInfo tz, DateTimeOffset now)
    {
        var local = TimeZoneInfo.ConvertTime(now, tz);
        DateTimeOffset Start(DateOnly d) => new(d.ToDateTime(TimeOnly.MinValue), tz.GetUtcOffset(d.ToDateTime(TimeOnly.MinValue)));
        var today = DateOnly.FromDateTime(local.DateTime);
        return (key ?? "ytd") switch
        {
            "30d" => new("30d", now.AddDays(-30), now),
            "qtr" => new("qtr", Start(new DateOnly(today.Year, ((today.Month - 1) / 3 * 3) + 1, 1)), now),
            "custom" when from is { } f && to is { } t && t >= f => new("custom", Start(f), Start(t.AddDays(1))),
            _ => new("ytd", Start(new DateOnly(today.Year, 1, 1)), now),
        };
    }

    /// <summary>First day of each of the last <paramref name="count"/> months ending with the month of <paramref name="now"/> (local), oldest first.</summary>
    public static IReadOnlyList<DateOnly> LastMonths(DateTimeOffset now, TimeZoneInfo tz, int count = 12)
    {
        var local = TimeZoneInfo.ConvertTime(now, tz);
        var first = new DateOnly(local.Year, local.Month, 1);
        return Enumerable.Range(0, count).Select(i => first.AddMonths(i - count + 1)).ToList();
    }
}

/// <summary>When a weekly or monthly schedule fires next, in the schedule's time zone (SDC-08: calendar arithmetic, never day offsets).</summary>
public static class Cadence
{
    public const string Weekly = "weekly", Monthly = "monthly";

    public static DateTimeOffset NextRun(string cadence, int? weekday, int? dayOfMonth, TimeOnly at, TimeZoneInfo tz, DateTimeOffset after)
    {
        var local = TimeZoneInfo.ConvertTime(after, tz);
        var day = DateOnly.FromDateTime(local.DateTime);
        for (var i = 0; i < 400; i++)
        {
            var d = day.AddDays(i);
            var match = cadence == Weekly ? (int)d.DayOfWeek == weekday : d.Day == dayOfMonth;
            if (!match) continue;
            var wall = d.ToDateTime(at);
            var candidate = new DateTimeOffset(wall, tz.GetUtcOffset(wall));
            if (candidate > after) return candidate.ToUniversalTime();
        }
        throw new InvalidOperationException("No next run within 400 days.");
    }

    /// <summary>Stable key of the run a time belongs to (idempotency: one delivery per schedule, window and recipient).</summary>
    public static string Window(DateTimeOffset scheduledFor) => scheduledFor.UtcDateTime.ToString("yyyy-MM-ddTHH:mm", System.Globalization.CultureInfo.InvariantCulture);
}

// ── Read-model rows (EF entities; written only by projections) ───────────────────────────────────────────────────────

public sealed class FactDocument : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public string Code { get; set; } = "";
    public string TypeCode { get; set; } = "";
    public string? TitleEn { get; set; }
    public string? TitleAr { get; set; }
    public string Classification { get; set; } = "internal";
    public string Status { get; set; } = "draft";
    public Guid OwnerId { get; set; }
    public string DepartmentCode { get; set; } = "";
    public string MasterLanguage { get; set; } = "en";
    public string[] Languages { get; set; } = [];
    public string TranslationStatus { get; set; } = "current";
    public bool AttestationRequired { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset? RetiredAt { get; set; }
    public DateOnly? NextReviewDate { get; set; }
    public bool IsReviewOverdue { get; set; }
    public int DaysOverdue { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class FactAttestation : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid AttestationId { get; set; }
    public Guid UserId { get; set; }
    public Guid DocumentId { get; set; }
    public Guid VersionId { get; set; }
    public string Status { get; set; } = "";
    public DateTimeOffset AssignedAt { get; set; }
    public DateTimeOffset DueAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string DepartmentCode { get; set; } = "";
    public Guid? ManagerId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class FactWorkflowInstance : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid InstanceId { get; set; }
    public string SubjectKind { get; set; } = "";
    public Guid SubjectId { get; set; }
    public Guid? DocumentId { get; set; }
    public Guid? OwnerId { get; set; }
    public string Status { get; set; } = "";
    public bool FastTrack { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
}

public sealed class FactWorkflowStep : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid TaskId { get; set; }
    public Guid InstanceId { get; set; }
    public string SubjectKind { get; set; } = "";
    public Guid? DocumentId { get; set; }
    public Guid? OwnerId { get; set; }
    public string StepNameEn { get; set; } = "";
    public string StepNameAr { get; set; } = "";
    public Guid AssigneeId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset DecidedAt { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public decimal Hours { get; set; }
    public bool WithinSla { get; set; }
    public string Decision { get; set; } = "";
    public bool SodDisabled { get; set; }
    public bool FastTrack { get; set; }
}

public sealed class FactReviewCycle : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid CycleId { get; set; }
    public Guid DocumentId { get; set; }
    public Guid? OwnerId { get; set; }
    public DateOnly? DueDate { get; set; }
    public DateTimeOffset CompletedAt { get; set; }
    public string Outcome { get; set; } = "";
    public int DaysLate { get; set; }
}

public sealed class FactSession : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid SessionId { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset At { get; set; }
    public bool Mobile { get; set; }
}

public sealed class ActivityHour : ITenantOwned
{
    public Guid TenantId { get; set; }
    public DateOnly Day { get; set; }
    public short Hour { get; set; }
    public int Sessions { get; set; }
    public int MobileSessions { get; set; }
    public int Searches { get; set; }
    public int AiQuestions { get; set; }
}

public sealed class ActivityItem : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public DateTimeOffset At { get; set; }
    public Guid? ActorId { get; set; }
    public string VerbKey { get; set; } = "";
    public string ObjectType { get; set; } = "";
    public string ObjectId { get; set; } = "";
    public string? ObjectLabelEn { get; set; }
    public string? ObjectLabelAr { get; set; }
    public string Icon { get; set; } = "activity";
    public string Tone { get; set; } = "t-navy";
    public string? ScopeDepartmentCode { get; set; }
    public Guid? ScopeOwnerId { get; set; }
    public string Classification { get; set; } = "internal";
    /// <summary>The document the item is about (visibility check for Confidential / Restricted items).</summary>
    public Guid? DocumentId { get; set; }
}

public sealed class MetricMonth : ITenantOwned
{
    public Guid TenantId { get; set; }
    public string Metric { get; set; } = "";
    public string Key { get; set; } = "";
    public DateOnly Month { get; set; }
    public decimal Value { get; set; }
    public string Source { get; set; } = "seed";
}

public sealed class IndexWeightsRow : ITenantOwned
{
    public Guid TenantId { get; set; }
    public short Attestation { get; set; }
    public short Reviews { get; set; }
    public short Coverage { get; set; }
    public short Sla { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
}

public sealed class SavedReport : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string? NameEn { get; set; }
    public string? NameAr { get; set; }
    public string Source { get; set; } = "";
    public string GroupBy { get; set; } = "";
    public string[] Fields { get; set; } = [];
    public string Filters { get; set; } = "{}";
    public string Chart { get; set; } = "bar";
    public string Tone { get; set; } = "t-navy";
    public Guid OwnerId { get; set; }
    public string[] SharedWith { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? LastRunAt { get; set; }

    public string Name(string lang) => (lang == "ar" ? NameAr ?? NameEn : NameEn ?? NameAr) ?? "";
}

public sealed class ReportSchedule : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid? ReportId { get; set; }
    public string? DashboardSection { get; set; }
    public string Cadence { get; set; } = Domain.Cadence.Weekly;
    public short? Weekday { get; set; }
    public short? DayOfMonth { get; set; }
    public TimeOnly AtTime { get; set; }
    public string Timezone { get; set; } = "UTC";
    public string Format { get; set; } = "pdf";
    public Guid[] RecipientUsers { get; set; } = [];
    public Guid[] RecipientGroups { get; set; } = [];
    public bool Active { get; set; } = true;
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset NextRunAt { get; set; }
    public DateTimeOffset? LastRunAt { get; set; }
    public string? LastStatus { get; set; }
}

public sealed class ScheduleRun : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid ScheduleId { get; set; }
    public string RunWindow { get; set; } = "";
    public Guid RecipientId { get; set; }
    public string Status { get; set; } = "sent";
    public Guid? FileId { get; set; }
    public int RowCount { get; set; }
    public string Language { get; set; } = "en";
    public DateTimeOffset At { get; set; }
}

public sealed class ExportJob : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid RequestedBy { get; set; }
    public string Target { get; set; } = "";
    public string Format { get; set; } = "pdf";
    public string Params { get; set; } = "{}";
    public string Status { get; set; } = "queued";
    public Guid? FileId { get; set; }
    public string? FileName { get; set; }
    public int? RowCount { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}
