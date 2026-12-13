using Epms.Modules.Att.Domain;
using Epms.Modules.Pub.Contracts;

namespace Epms.Modules.Att.Tests;

public class AttStateMachineTests
{
    [Theory]
    [InlineData(AttStatuses.Assigned, AttStateMachine.Open, true, AttStatuses.InProgress)]
    [InlineData(AttStatuses.InProgress, AttStateMachine.Acknowledge, true, AttStatuses.Completed)]
    [InlineData(AttStatuses.Overdue, AttStateMachine.Acknowledge, true, AttStatuses.Completed)]
    [InlineData(AttStatuses.Overdue, AttStateMachine.Open, true, AttStatuses.Overdue)]
    [InlineData(AttStatuses.Assigned, AttStateMachine.Decline, true, AttStatuses.Declined)]
    [InlineData(AttStatuses.InProgress, AttStateMachine.MarkOverdue, true, AttStatuses.Overdue)]
    [InlineData(AttStatuses.Overdue, AttStateMachine.Cancel, true, AttStatuses.Cancelled)]
    public void Allowed_transitions_lead_to_the_expected_status(string from, string action, bool allowed, string to)
    {
        Assert.Equal(allowed, AttStateMachine.CanApply(from, action));
        Assert.Equal(to, AttStateMachine.Next(from, action));
    }

    [Theory]
    [InlineData(AttStatuses.Completed, AttStateMachine.Acknowledge)]
    [InlineData(AttStatuses.Completed, AttStateMachine.Cancel)]
    [InlineData(AttStatuses.Completed, AttStateMachine.Decline)]
    [InlineData(AttStatuses.Declined, AttStateMachine.Acknowledge)]
    [InlineData(AttStatuses.Cancelled, AttStateMachine.Open)]
    [InlineData(AttStatuses.Overdue, AttStateMachine.MarkOverdue)]
    public void Closed_requests_cannot_change(string from, string action) => Assert.False(AttStateMachine.CanApply(from, action));

    [Fact]
    public void Open_statuses_are_assigned_in_progress_and_overdue()
    {
        Assert.Equal(new[] { AttStatuses.Assigned, AttStatuses.InProgress, AttStatuses.Overdue }.Order(), AttStatuses.Open.Order());
        Assert.False(AttStatuses.IsOpen(AttStatuses.Completed));
    }
}

public class AttDatesTests
{
    private static readonly TimeZoneInfo Riyadh = TimeZoneInfo.FindSystemTimeZoneById("Asia/Riyadh");

    [Fact]
    public void Due_is_the_end_of_the_local_day_n_days_after_assignment()
    {
        // 22:30 UTC on 1 Dec is already 2 Dec in Riyadh: 14 days later is 16 Dec, 23:59:59 local = 20:59:59 UTC.
        var due = AttDates.DueAt(new DateTimeOffset(2026, 12, 1, 22, 30, 0, TimeSpan.Zero), 14, Riyadh);
        Assert.Equal(new DateTimeOffset(2026, 12, 16, 20, 59, 59, TimeSpan.Zero), due);
    }

    [Fact]
    public void Days_overdue_counts_calendar_days_after_the_due_day()
    {
        var due = AttDates.EndOfDay(new DateOnly(2026, 12, 11), Riyadh);
        Assert.Equal(0, AttDates.DaysOverdue(due, new DateOnly(2026, 12, 11), Riyadh));
        Assert.Equal(2, AttDates.DaysOverdue(due, new DateOnly(2026, 12, 13), Riyadh));
        Assert.Equal(0, AttDates.DaysOverdue(due, new DateOnly(2026, 12, 1), Riyadh));
    }

    [Theory]
    [InlineData(3, 7)]
    [InlineData(7, 7)]
    [InlineData(10, 10)]
    public void Evidence_is_kept_at_least_seven_years(int typeYears, int expected) =>
        Assert.Equal(new DateOnly(2026 + expected, 12, 13), AttDates.RetainUntil(new DateTimeOffset(2026, 12, 13, 8, 0, 0, TimeSpan.Zero), typeYears));
}

public class AttScheduleTests
{
    private static readonly AttSchedule.Step[] Default =
    [
        new(-3, "remind", "assignee"), new(0, "remind", "assignee"), new(7, "escalate", "line_manager"), new(14, "escalate", "department_head"),
    ];
    private static bool SunToThu(DateOnly d) => d.DayOfWeek is not (DayOfWeek.Friday or DayOfWeek.Saturday);

    [Fact]
    public void Default_rules_follow_the_acceptance_example()
    {
        // M10-US-06: due 17 Dec → reminders 14, 17, 20, 23 Dec; line manager 24 Dec (+7); department head 31 Dec (+14).
        var due = new DateOnly(2026, 12, 17);
        var m = AttSchedule.Milestones(due, Default, 3, _ => true);
        Assert.Equal(new[] { 14, 17, 20, 23, 24, 31 }, m.Select(x => x.Day.Day));
        Assert.Equal(ReminderKindsAtt.EscManager, m.Single(x => x.Day == new DateOnly(2026, 12, 24)).Kind);
        Assert.Equal(ReminderKindsAtt.EscHead, m.Single(x => x.Day == new DateOnly(2026, 12, 31)).Kind);
        Assert.Equal(2, m.Count(x => x.Kind == ReminderKindsAtt.OverdueRepeat));
        Assert.Equal(m.Count, m.Select(x => (x.Kind, x.Seq)).Distinct().Count()); // every send has its own log key
    }

    [Fact]
    public void Repeats_stop_at_the_first_escalation() =>
        Assert.DoesNotContain(AttSchedule.Milestones(new DateOnly(2026, 12, 17), Default, 3, _ => true), x => x.Kind == ReminderKindsAtt.OverdueRepeat && x.Day > new DateOnly(2026, 12, 24));

    [Fact]
    public void Without_escalations_repeats_run_to_the_last_step()
    {
        AttSchedule.Step[] steps = [new(-3, "remind", "assignee"), new(0, "remind", "assignee"), new(9, "remind", "assignee")];
        var m = AttSchedule.Milestones(new DateOnly(2026, 12, 17), steps, 3, _ => true);
        Assert.Equal(new[] { 14, 17, 20, 23, 26 }, m.Select(x => x.Day.Day));
    }

    [Fact]
    public void A_send_on_a_weekend_moves_to_the_next_working_day()
    {
        var m = AttSchedule.Milestones(new DateOnly(2026, 12, 15), Default, 3, SunToThu); // due Tue 15th: +3 = Fri 18th
        var friday = m.Single(x => x.Day == new DateOnly(2026, 12, 18));
        Assert.Equal(DayOfWeek.Friday, friday.Day.DayOfWeek);
        Assert.Equal(DayOfWeek.Sunday, friday.SendOn.DayOfWeek);
        Assert.All(m, x => Assert.True(SunToThu(x.SendOn)));
    }

    [Fact]
    public void No_repeat_without_a_repeat_interval() =>
        Assert.DoesNotContain(AttSchedule.Milestones(new DateOnly(2026, 12, 13), Default, null, _ => true), x => x.Kind == ReminderKindsAtt.OverdueRepeat);
}

public class AttGateTests
{
    private static readonly ReadProof All = new(true, 180, true);
    private static readonly Guid A1 = Guid.NewGuid(), A2 = Guid.NewGuid();

    [Fact]
    public void Nothing_read_misses_every_condition()
    {
        var g = AttGate.Evaluate(All, null, [A1, A2], false, false);
        Assert.Equal(new[] { AttGate.Scroll, AttGate.Time, AttGate.Attachments }, g.Missing);
        Assert.False(g.CanAcknowledge);
    }

    [Fact]
    public void All_conditions_met_allows_acknowledging_unless_the_quiz_is_pending()
    {
        var p = new ReadProgress { MaxScrollPct = 98, ActiveSeconds = 180, AttachmentsOpened = [A1, A2] };
        Assert.True(AttGate.Evaluate(All, p, [A1, A2], false, false).CanAcknowledge);
        var quiz = AttGate.Evaluate(All, p, [A1, A2], true, false);
        Assert.True(quiz.ReadProofMet);
        Assert.False(quiz.CanAcknowledge);
        Assert.True(AttGate.Evaluate(All, p, [A1, A2], true, true).CanAcknowledge);
    }

    [Fact]
    public void One_unopened_attachment_keeps_the_gate_closed()
    {
        var p = new ReadProgress { MaxScrollPct = 100, ActiveSeconds = 600, AttachmentsOpened = [A1] };
        Assert.Equal(new[] { AttGate.Attachments }, AttGate.Evaluate(All, p, [A1, A2], false, false).Missing);
    }

    [Fact]
    public void No_read_proof_means_nothing_is_missing() => Assert.Empty(AttGate.Evaluate(null, null, [A1], false, false).Missing);

    [Fact]
    public void Attachments_condition_without_attachments_is_ignored() =>
        Assert.DoesNotContain(AttGate.Attachments, AttGate.Evaluate(All, new ReadProgress { MaxScrollPct = 100, ActiveSeconds = 200 }, [], false, false).Missing);

    [Theory]
    [InlineData(15, 15, 15)]   // normal beat
    [InlineData(999, 15, 17)]  // a tampered client claiming 999 s gets elapsed + 2
    [InlineData(999, 300, 20)] // never more than 20 s per beat
    [InlineData(15, 1, 3)]     // beats faster than the cadence gain nothing
    [InlineData(-5, 15, 0)]
    public void Heartbeats_are_capped_by_elapsed_time(int requested, int elapsed, int expected)
    {
        var now = new DateTimeOffset(2026, 12, 13, 8, 0, 0, TimeSpan.Zero);
        Assert.Equal(expected, AttGate.AcceptedSeconds(requested, now.AddSeconds(-elapsed), now));
    }

    [Fact]
    public void The_first_beat_is_capped_at_the_per_beat_maximum() =>
        Assert.Equal(20, AttGate.AcceptedSeconds(999, null, DateTimeOffset.UtcNow));
}

public class AttStatementTests
{
    [Fact]
    public void Statement_renders_title_and_version_without_the_v()
    {
        var text = AttStatement.Render(AttStatement.DefaultEn, "Acceptable Use Policy", "v3.1");
        Assert.StartsWith("I confirm that I have read and understood the Acceptable Use Policy (version 3.1)", text);
        Assert.Contains("(الإصدار 3.1)", AttStatement.Render(AttStatement.DefaultAr, "سياسة الاستخدام المقبول", "v3.1"));
    }

    [Fact]
    public void Hash_is_lowercase_sha256_and_changes_with_one_character()
    {
        var a = AttStatement.Hash("I agree.");
        Assert.Matches("^[0-9a-f]{64}$", a);
        Assert.NotEqual(a, AttStatement.Hash("I agree!"));
        Assert.Equal(a, AttStatement.Hash("I agree."));
    }
}

public class AttFunnelTests
{
    [Theory]
    [InlineData(2480, 2190, 1905, 1587, "ack")]
    [InlineData(100, 40, 35, 30, "opened")]
    [InlineData(100, 90, 40, 38, "read")]
    public void Biggest_drop_names_the_weakest_step(int a, int o, int r, int k, string expected) =>
        Assert.Equal(expected, AttFunnel.BiggestDrop(new FunnelCounts(a, o, r, k)));

    [Fact]
    public void No_activity_has_no_insight()
    {
        Assert.Null(AttFunnel.BiggestDrop(new FunnelCounts(0, 0, 0, 0)));
        Assert.Null(AttFunnel.BiggestDrop(new FunnelCounts(50, 0, 0, 0)));
        Assert.Null(AttFunnel.BiggestDrop(new FunnelCounts(50, 50, 50, 50)));
    }

    [Theory]
    [InlineData(1, 3, 33)]
    [InlineData(1, 2, 50)]
    [InlineData(5, 0, 0)]
    [InlineData(1587, 2480, 64)]
    public void Pct_rounds_half_away_from_zero(int part, int whole, int expected) => Assert.Equal(expected, AttFunnel.Pct(part, whole));
}
