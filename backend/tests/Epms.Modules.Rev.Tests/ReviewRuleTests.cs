using System.Text.RegularExpressions;
using Epms.Modules.Rev.Domain;

namespace Epms.Modules.Rev.Tests;

/// <summary>M13 §12 unit level: next dates across month ends and leap years, stages, escalation targets, outcomes, retention and holds.</summary>
public sealed class ReviewRuleTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

    // Offsets as a tenant would configure them in M02 (test data, not code defaults).
    private static List<ReviewMilestone> Steps(string due, params (int Offset, string Action)[] steps) =>
        [.. steps.Select(s => new ReviewMilestone(D(due).AddDays(s.Offset), s.Offset, s.Action, s.Action == "escalate" ? "department_head" : "owner"))];

    private static readonly (int, string)[] Standard = [(-90, "remind"), (-60, "remind"), (-30, "remind"), (0, "remind"), (15, "escalate")];

    [Theory]
    [InlineData("2026-12-10", 12, "2027-12-10")]
    [InlineData("2026-12-10", 24, "2028-12-10")]
    [InlineData("2028-02-29", 12, "2029-02-28")]   // 2029-02-29 doesn't exist
    [InlineData("2026-08-31", 6, "2027-02-28")]
    [InlineData("2027-08-31", 6, "2028-02-29")]    // leap year keeps the 29th
    [InlineData("2026-01-31", 1, "2026-02-28")]
    [InlineData("2026-03-31", 36, "2029-03-31")]
    public void Next_review_date_clamps_to_the_month_end(string anchor, int months, string expected) =>
        Assert.Equal(D(expected), ReviewRules.NextReviewDate(D(anchor), months));

    [Fact]
    public void Stage_names_and_ranks_only_move_forward()
    {
        Assert.True(ReviewStages.Rank("d90") < ReviewStages.Rank("d60"));
        Assert.True(ReviewStages.Rank("d60") < ReviewStages.Rank("d30"));
        Assert.True(ReviewStages.Rank("d30") < ReviewStages.Rank(ReviewStages.Due));
        Assert.True(ReviewStages.Rank(ReviewStages.Due) < ReviewStages.Rank(ReviewStages.Escalated));
        Assert.Equal(0, ReviewStages.Rank(ReviewStages.None));
        var m = Steps("2027-03-01", Standard);
        Assert.Equal(["d90", "d60", "d30", "due", "escalated"], m.Select(x => x.Stage));
        // Never backwards: an older milestone doesn't lower the stage.
        Assert.Equal("d30", ReviewRules.Advance("d30", [m[0], m[1]]));
        Assert.Equal("escalated", ReviewRules.Advance("d30", [m[4]]));
    }

    [Fact]
    public void Cycle_opens_at_the_first_reminder_and_custom_offsets_are_used()
    {
        var m = Steps("2027-03-01", Standard);
        Assert.False(ReviewRules.ShouldOpen(D("2026-11-30"), m, D("2027-03-01")));
        Assert.True(ReviewRules.ShouldOpen(D("2026-12-01"), m, D("2027-03-01")));
        // A tenant that changed its offsets to 60, 14 and 0 days.
        var custom = Steps("2027-03-01", (-60, "remind"), (-14, "remind"), (0, "remind"));
        Assert.False(ReviewRules.ShouldOpen(D("2026-12-01"), custom, D("2027-03-01")));
        Assert.True(ReviewRules.ShouldOpen(D("2026-12-31"), custom, D("2027-03-01")));
        Assert.Equal(["d60", "d14", "due"], custom.Select(x => x.Stage));
        // No rule at all: the cycle opens on the date.
        Assert.True(ReviewRules.ShouldOpen(D("2027-03-01"), [], D("2027-03-01")));
    }

    [Fact]
    public void Arrived_sends_the_latest_of_each_family_once_and_respects_the_send_hour()
    {
        var m = Steps("2027-03-01", Standard);
        // Opening late (60 days before): d90 is skipped silently, d60 is sent.
        var (send, skip) = ReviewRules.Arrived(m, D("2026-12-31"), sendToday: true, _ => false);
        Assert.Equal(["d60"], send.Select(x => x.Stage));
        Assert.Equal(["d90"], skip.Select(x => x.Stage));
        // Before 08:00 tenant time, today's milestone waits.
        (send, _) = ReviewRules.Arrived(m, D("2026-12-31"), sendToday: false, x => x.Stage == "d90");
        Assert.Empty(send);
        // Already handled → nothing (rerun the same day).
        (send, skip) = ReviewRules.Arrived(m, D("2026-12-31"), true, x => x.Stage is "d90" or "d60");
        Assert.Empty(send); Assert.Empty(skip);
        // 15 days overdue: the escalation is sent as well as the latest reminder.
        (send, _) = ReviewRules.Arrived(m, D("2027-03-16"), true, x => x.Stage is "d90" or "d60" or "d30");
        Assert.Equal(["due", "escalated"], send.Select(x => x.Stage));
    }

    [Fact]
    public void Escalation_goes_to_the_head_then_up_the_tree_then_nobody()
    {
        Guid owner = Guid.NewGuid(), head = Guid.NewGuid(), parentHead = Guid.NewGuid();
        Assert.Equal(head, ReviewRules.EscalationTarget(owner, [("FIN", head), ("EXE", parentHead)]));
        // The owner is the head → the parent unit's head.
        Assert.Equal(parentHead, ReviewRules.EscalationTarget(owner, [("FIN", owner), ("EXE", parentHead)]));
        // Vacant head → the parent's.
        Assert.Equal(parentHead, ReviewRules.EscalationTarget(owner, [("FIN", null), ("EXE", parentHead)]));
        // No one → the caller alerts the policy administrators.
        Assert.Null(ReviewRules.EscalationTarget(owner, [("FIN", owner), ("EXE", null)]));
        Assert.Null(ReviewRules.EscalationTarget(owner, []));
    }

    [Fact]
    public void Outcome_validation()
    {
        Assert.Empty(ReviewRules.Validate(new OutcomeInput("no_change", null), 2000));
        Assert.Empty(ReviewRules.Validate(new OutcomeInput("major", "x"), 2000));
        Assert.Equal(["review_outcome_invalid"], ReviewRules.Validate(new OutcomeInput("maybe", null), 2000)["outcome"]);
        Assert.Equal(["review_outcome_invalid"], ReviewRules.Validate(new OutcomeInput(null, null), 2000)["outcome"]);
        Assert.Equal(["review_notes_required"], ReviewRules.Validate(new OutcomeInput("retire", "  "), 2000)["notes"]);
        Assert.Empty(ReviewRules.Validate(new OutcomeInput("retire", "Replaced by POL-IT-0020"), 2000));
        Assert.Equal(["review_notes_too_long"], ReviewRules.Validate(new OutcomeInput("no_change", new string('a', 2001)), 2000)["notes"]);
        Assert.True(ReviewRules.OnTime(D("2026-11-15"), D("2026-11-15")));
        Assert.False(ReviewRules.OnTime(D("2026-11-15"), D("2026-11-16")));
        Assert.Equal(15, ReviewRules.DaysOverdue(D("2026-11-15"), D("2026-11-30")));
        Assert.Equal(0, ReviewRules.DaysOverdue(D("2026-11-15"), D("2026-11-01")));
    }

    private static RetentionCandidate V(string status, string? ended, string? archived = null, bool purged = false, bool current = false,
        string code = "PRC-FN-0003", string type = "PRC", string dept = "FIN") =>
        new(Guid.NewGuid(), Guid.NewGuid(), code, type, dept, status, ended is null ? null : D(ended), archived is null ? null : D(archived), purged, current);

    [Fact]
    public void Retention_archives_then_purges_and_never_touches_drafts_or_the_version_in_force()
    {
        var today = D("2026-12-13");
        Assert.Equal("archive", RetentionRules.Due(V("superseded", "2024-12-13"), 24, 84, today));
        Assert.Null(RetentionRules.Due(V("superseded", "2024-12-14"), 24, 84, today));
        Assert.Equal("archive", RetentionRules.Due(V("retired", "2022-01-01"), 24, 84, today));
        Assert.Equal("purge", RetentionRules.Due(V("archived", "2017-03-01", "2019-03-01"), 24, 84, today));
        Assert.Null(RetentionRules.Due(V("archived", "2020-03-01", "2022-03-01"), 24, 84, today));
        Assert.Equal("purge", RetentionRules.Due(V("archived", null, "2017-01-01"), 24, 84, today)); // no end date → archive date
        Assert.Null(RetentionRules.Due(V("archived", "2010-01-01", purged: true), 24, 84, today));
        Assert.Null(RetentionRules.Due(V("draft", "2010-01-01"), 24, 84, today));
        Assert.Null(RetentionRules.Due(V("in_review", "2010-01-01"), 24, 84, today));
        Assert.Null(RetentionRules.Due(V("published", "2010-01-01", current: true), 24, 84, today));
    }

    [Fact]
    public void Holds_of_every_scope_type_match()
    {
        var v = V("archived", "2014-06-01", code: "POL-LG-0009", type: "POL", dept: "LEG");
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), t = Guid.NewGuid();
        Assert.Equal([a], RetentionRules.MatchingHolds(v, [new HoldScope(a, "document", "pol-lg-0009"), new HoldScope(Guid.NewGuid(), "document", "POL-LG-0001")]));
        Assert.Equal([b], RetentionRules.MatchingHolds(v, [new HoldScope(b, "document_type", "POL"), new HoldScope(Guid.NewGuid(), "document_type", "PRC")]));
        Assert.Equal([c], RetentionRules.MatchingHolds(v, [new HoldScope(c, "org_unit", "LEG"), new HoldScope(Guid.NewGuid(), "org_unit", "FIN")]));
        Assert.Equal([t], RetentionRules.MatchingHolds(v, [new HoldScope(t, "tenant", null)]));
        Assert.Empty(RetentionRules.MatchingHolds(v, []));
    }

    /// <summary>DoD: reminder offsets, escalation days and retention periods come only from configuration (no 90/60/30/15 outside defaults).</summary>
    [Fact]
    public void No_hard_coded_reminder_numbers_in_m13_code()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "Modules", "Epms.Modules.Rev"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var root = Path.Combine(dir!.FullName, "src", "Modules", "Epms.Modules.Rev");
        var files = Directory.GetFiles(Path.Combine(root, "Domain"), "*.cs").Concat(Directory.GetFiles(Path.Combine(root, "Application"), "*.cs"))
            .Where(p => Path.GetFileName(p) is not ("ReviewDefaults.cs" or "RevSeeder.cs"));
        var literal = new Regex(@"(?<![\w.""-])(90|60|30|15)(?![\w.""-])");
        var hits = files.SelectMany(p => File.ReadAllLines(p).Select((l, i) => (p, i, l)))
            .Where(x => !x.l.TrimStart().StartsWith("//", StringComparison.Ordinal) && !x.l.TrimStart().StartsWith("///", StringComparison.Ordinal) && literal.IsMatch(x.l))
            .Select(x => $"{Path.GetFileName(x.p)}:{x.i + 1}: {x.l.Trim()}").ToList();
        Assert.True(hits.Count == 0, string.Join('\n', hits));
    }
}
