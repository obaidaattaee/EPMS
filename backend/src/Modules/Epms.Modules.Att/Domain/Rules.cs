using System.Security.Cryptography;
using System.Text;
using Epms.Modules.Pub.Contracts;

namespace Epms.Modules.Att.Domain;

/// <summary>The attestation state machine (SRS §6.4): Assigned → InProgress → Completed / Declined; Overdue → Completed (late); any open → Cancelled.</summary>
public static class AttStateMachine
{
    public const string Open = "open", Progress = "progress", Acknowledge = "acknowledge", Decline = "decline", MarkOverdue = "overdue", Cancel = "cancel";

    public static bool CanApply(string status, string action) => (status, action) switch
    {
        (AttStatuses.Assigned, Open) => true,
        (AttStatuses.Overdue, Open) => true,
        (AttStatuses.Assigned or AttStatuses.InProgress or AttStatuses.Overdue, Progress) => true,
        (AttStatuses.Assigned or AttStatuses.InProgress or AttStatuses.Overdue, Acknowledge) => true,
        (AttStatuses.Assigned or AttStatuses.InProgress or AttStatuses.Overdue, Decline) => true,
        (AttStatuses.Assigned or AttStatuses.InProgress, MarkOverdue) => true,
        (AttStatuses.Assigned or AttStatuses.InProgress or AttStatuses.Overdue, Cancel) => true,
        _ => false,
    };

    /// <summary>The status after a successful action. Opening an overdue request keeps it overdue (the flag stays until it is done).</summary>
    public static string Next(string status, string action) => action switch
    {
        Open or Progress => status == AttStatuses.Assigned ? AttStatuses.InProgress : status,
        Acknowledge => AttStatuses.Completed,
        Decline => AttStatuses.Declined,
        MarkOverdue => AttStatuses.Overdue,
        Cancel => AttStatuses.Cancelled,
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };
}

public static class AttDates
{
    /// <summary>BR-06: due = assignment day (tenant calendar) + N calendar days, at 23:59:59 tenant time.</summary>
    public static DateTimeOffset DueAt(DateTimeOffset assignedUtc, int days, TimeZoneInfo tz) => EndOfDay(LocalDay(assignedUtc, tz).AddDays(days), tz);

    public static DateTimeOffset EndOfDay(DateOnly day, TimeZoneInfo tz)
    {
        var local = day.ToDateTime(new TimeOnly(23, 59, 59), DateTimeKind.Unspecified);
        return new DateTimeOffset(local, tz.GetUtcOffset(local)).ToUniversalTime();
    }

    public static DateOnly LocalDay(DateTimeOffset utc, TimeZoneInfo tz) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utc, tz).DateTime);

    /// <summary>Calendar days past due (0 while not yet due).</summary>
    public static int DaysOverdue(DateTimeOffset dueAt, DateOnly today, TimeZoneInfo tz) => Math.Max(0, today.DayNumber - LocalDay(dueAt, tz).DayNumber);

    /// <summary>Retention for evidence (BR-16): seven years after completion at least.</summary>
    public static DateOnly RetainUntil(DateTimeOffset completedUtc, int typeRetentionYears) =>
        DateOnly.FromDateTime(completedUtc.UtcDateTime).AddYears(Math.Max(7, typeRetentionYears));
}

/// <summary>One scheduled send: its log key (kind + seq), the day it falls on and the day it is sent (next working day).</summary>
public sealed record AttMilestone(string Kind, int Seq, DateOnly Day, DateOnly SendOn);

/// <summary>
/// BR-07 / ATT-06 schedule from the tenant's attestation rule set (M02 reminder rules): reminders before and on the due day, a reminder every
/// N days after it, escalation to the line manager and the department head. Dates are calendar days; a send that falls on a non-working day moves
/// to the next working day. Repeats stop at the first escalation.
/// </summary>
public static class AttSchedule
{
    public sealed record Step(int OffsetDays, string Action, string Target);

    public static IReadOnlyList<AttMilestone> Milestones(DateOnly due, IReadOnlyList<Step> steps, int? repeatEveryDays, Func<DateOnly, bool> isWorkingDay)
    {
        var list = new List<AttMilestone>();
        foreach (var s in steps)
        {
            var kind = s.Action == "escalate"
                ? s.Target == "department_head" ? ReminderKindsAtt.EscHead : ReminderKindsAtt.EscManager
                : s.OffsetDays < 0 ? ReminderKindsAtt.BeforeDue : s.OffsetDays == 0 ? ReminderKindsAtt.Due : ReminderKindsAtt.OverdueRepeat;
            var seq = kind == ReminderKindsAtt.OverdueRepeat ? 1000 + s.OffsetDays : 0;
            var day = due.AddDays(s.OffsetDays);
            list.Add(new AttMilestone(kind, seq, day, NextWorking(day, isWorkingDay)));
        }
        // Repeats run after the due day until the first escalation takes over (M10-US-06: due 17 Dec → 20, 23 Dec; manager on 24 Dec).
        var firstEscalation = steps.Where(s => s.Action == "escalate").Select(s => (int?)s.OffsetDays).Min();
        var stop = firstEscalation ?? (steps.Count == 0 ? 0 : steps.Max(s => s.OffsetDays) + 1);
        if (repeatEveryDays is > 0 and var every)
            for (int n = 1, offset = every; offset < stop; n++, offset += every)
            {
                var day = due.AddDays(offset);
                if (list.Any(m => m.Day == day && m.Kind is ReminderKindsAtt.OverdueRepeat)) continue;
                list.Add(new AttMilestone(ReminderKindsAtt.OverdueRepeat, n, day, NextWorking(day, isWorkingDay)));
            }
        return list.OrderBy(m => m.Day).ThenBy(m => m.Kind, StringComparer.Ordinal).ToList();
    }

    public static DateOnly NextWorking(DateOnly day, Func<DateOnly, bool> isWorkingDay)
    {
        for (var i = 0; i < 14 && !isWorkingDay(day); i++) day = day.AddDays(1);
        return day;
    }
}

public sealed record GateResult(IReadOnlyList<string> Missing, bool QuizRequired, bool QuizPassed)
{
    public bool ReadProofMet => Missing.Count == 0;
    public bool CanAcknowledge => ReadProofMet && (!QuizRequired || QuizPassed);
}

/// <summary>ATT-03 / ATT-04: the server decides whether the read-proof conditions of the publication are met (the client only reports progress).</summary>
public static class AttGate
{
    public const int ScrollThresholdPct = 98;
    public const string Scroll = "scroll", Time = "time", Attachments = "attachments";

    public static GateResult Evaluate(ReadProof? proof, ReadProgress? progress, IReadOnlyCollection<Guid> attachmentIds, bool quizRequired, bool quizPassed)
    {
        var missing = new List<string>();
        if (proof is not null)
        {
            if (proof.ScrollToEnd && (progress?.MaxScrollPct ?? 0) < ScrollThresholdPct) missing.Add(Scroll);
            if (proof.MinReadingSeconds is > 0 and var min && (progress?.ActiveSeconds ?? 0) < min) missing.Add(Time);
            if (proof.OpenAttachments && attachmentIds.Count > 0 && attachmentIds.Except(progress?.AttachmentsOpened ?? []).Any()) missing.Add(Attachments);
        }
        return new GateResult(missing, quizRequired, quizPassed);
    }

    /// <summary>
    /// A heartbeat can add at most the time since the previous one plus a little slack (15 s cadence): a tampered client cannot jump the clock.
    /// </summary>
    public static int AcceptedSeconds(int requested, DateTimeOffset? lastHeartbeat, DateTimeOffset now, int maxPerBeat = 20)
    {
        if (requested <= 0) return 0;
        var elapsed = lastHeartbeat is { } last ? (int)Math.Ceiling((now - last).TotalSeconds) : maxPerBeat;
        return Math.Min(requested, Math.Min(maxPerBeat, Math.Max(0, elapsed + 2)));
    }
}

public static class AttStatement
{
    public const string DefaultEn = "I confirm that I have read and understood the {title} (version {version}) and agree to comply with it. " +
                                    "I understand that violations may lead to disciplinary action.";
    public const string DefaultAr = "أقر بأنني قرأت {title} (الإصدار {version}) وفهمته، وأوافق على الالتزام به. وأدرك أن المخالفة قد تعرّضني لإجراءات تأديبية.";

    public static string Render(string template, string title, string version) =>
        template.Replace("{title}", title, StringComparison.Ordinal).Replace("{version}", version.TrimStart('v'), StringComparison.Ordinal);

    public static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

public sealed record FunnelCounts(int Assigned, int Opened, int ReadFully, int Acknowledged);

public static class AttFunnel
{
    /// <summary>The step with the biggest drop: "opened" (assigned→opened), "read" (opened→read) or "ack" (read→acknowledged); null when no activity.</summary>
    public static string? BiggestDrop(FunnelCounts f)
    {
        if (f.Assigned == 0 || f.Opened == 0) return null;
        var drops = new[] { ("opened", f.Assigned - f.Opened), ("read", f.Opened - f.ReadFully), ("ack", f.ReadFully - f.Acknowledged) };
        var top = drops.MaxBy(d => d.Item2);
        return top.Item2 <= 0 ? null : top.Item1;
    }

    public static int Pct(int part, int whole) => whole <= 0 ? 0 : (int)Math.Round(100.0 * part / whole, MidpointRounding.AwayFromZero);
}
