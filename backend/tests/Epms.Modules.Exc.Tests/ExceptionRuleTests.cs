using Epms.Modules.Exc.Application;
using Epms.Modules.Exc.Domain;

namespace Epms.Modules.Exc.Tests;

/// <summary>M14 §12 unit level: risk boundaries, every legal and illegal transition (SRS §6.5), expiry at month ends, routing precedence, SoD.</summary>
public sealed class ExceptionRuleTests
{
    [Theory]
    [InlineData(1, "low"), InlineData(4, "low"), InlineData(5, "medium"), InlineData(9, "medium"), InlineData(10, "high"), InlineData(16, "high"),
     InlineData(17, "critical"), InlineData(25, "critical")]
    public void Risk_level_boundaries(int score, string level) => Assert.Equal(level, RiskLevels.Of(score));

    [Fact]
    public void Every_score_of_the_matrix_has_a_level()
    {
        for (var l = 1; l <= 5; l++)
            for (var i = 1; i <= 5; i++)
                Assert.Contains(RiskLevels.Of(l * i), RiskLevels.All);
    }

    private static readonly (string From, string To)[] LegalMoves =
    [
        ("draft", "pending"), ("draft", "closed"),
        ("pending", "approved"), ("pending", "rejected"), ("pending", "closed"),
        ("approved", "expired"), ("approved", "closed"), ("approved", "revoked"),
        ("expired", "closed"),
    ];

    public static TheoryData<string, string> Legal => new(LegalMoves.Select(m => (m.From, m.To)));

    [Theory, MemberData(nameof(Legal))]
    public void Legal_transitions_are_allowed(string from, string to)
    {
        Assert.True(ExceptionStateMachine.CanMove(from, to));
        var e = new ExceptionRecord { Status = from };
        e.MoveTo(to, DateTimeOffset.UnixEpoch);
        Assert.Equal(to, e.Status);
    }

    [Fact]
    public void Every_other_transition_is_refused()
    {
        var legal = LegalMoves.ToHashSet();
        foreach (var from in ExceptionStatuses.All)
            foreach (var to in ExceptionStatuses.All)
            {
                if (legal.Contains((from, to))) continue;
                Assert.False(ExceptionStateMachine.CanMove(from, to), $"{from} → {to}");
                var e = new ExceptionRecord { Status = from };
                Assert.Throws<InvalidTransitionException>(() => e.MoveTo(to, DateTimeOffset.UnixEpoch));
                Assert.Equal(from, e.Status);
            }
    }

    [Theory]
    [InlineData("rejected"), InlineData("closed"), InlineData("revoked")]
    public void Terminal_states_have_no_exit(string s)
    {
        Assert.True(ExceptionStatuses.IsTerminal(s));
        Assert.Empty(ExceptionStateMachine.Next(s));
    }

    [Fact]
    public void Decisions_and_endings_are_stamped()
    {
        var at = new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);
        var e = new ExceptionRecord { Status = ExceptionStatuses.Pending };
        e.MoveTo(ExceptionStatuses.Approved, at);
        Assert.Equal(at, e.DecidedAt);
        Assert.Null(e.EndedAt);
        e.MoveTo(ExceptionStatuses.Revoked, at.AddDays(1));
        Assert.Equal(at.AddDays(1), e.EndedAt);
    }

    [Theory]
    [InlineData("2026-12-10", 6, "2027-06-10")]
    [InlineData("2026-01-31", 1, "2026-02-28")]
    [InlineData("2028-01-31", 1, "2028-02-29")]
    [InlineData("2026-08-31", 6, "2027-02-28")]
    [InlineData("2026-03-31", 12, "2027-03-31")]
    [InlineData("2026-12-31", 3, "2027-03-31")]
    public void Expiry_is_start_plus_months_clamped_to_month_end(string start, int months, string expiry) =>
        Assert.Equal(DateOnly.Parse(expiry), ExceptionPeriod.Expiry(DateOnly.Parse(start), months));

    [Fact]
    public void Renewal_starts_the_day_after_expiry() =>
        Assert.Equal(new DateOnly(2026, 12, 21), ExceptionPeriod.RenewalStart(new DateOnly(2026, 12, 20)));

    [Theory]
    [InlineData(12, new[] { 3, 6, 12 })]
    [InlineData(6, new[] { 3, 6 })]
    [InlineData(9, new[] { 3, 6, 9 })]
    [InlineData(2, new[] { 2 })]
    public void Duration_choices_follow_the_tenant_maximum(int max, int[] expected) => Assert.Equal(expected, ExceptionPeriod.Choices(max));

    [Theory]
    [InlineData("approved", 30, true), InlineData("approved", 31, false), InlineData("approved", 0, true), InlineData("expired", -40, true),
     InlineData("pending", 10, false), InlineData("closed", -5, false)]
    public void Renewal_window(string status, int daysLeft, bool allowed)
    {
        var today = new DateOnly(2026, 11, 20);
        Assert.Equal(allowed, ExceptionStateMachine.CanRenew(status, today.AddDays(daysLeft), today, 30));
    }

    [Fact]
    public void Type_and_risk_rule_beats_risk_only_rule()
    {
        Guid riskOnly = Guid.NewGuid(), typed = Guid.NewGuid(), other = Guid.NewGuid();
        RoutingCandidate[] rules =
        [
            new(Guid.NewGuid(), null, "high", riskOnly, 0),
            new(Guid.NewGuid(), "STD", "high", typed, 5),
            new(Guid.NewGuid(), "POL", "high", other, 1),
            new(Guid.NewGuid(), null, "low", other, 0),
        ];
        Assert.Equal(typed, Routing.Pick(rules, "STD", "high")!.TemplateId);
        Assert.Equal(riskOnly, Routing.Pick(rules, "PRC", "high")!.TemplateId);
        Assert.Null(Routing.Pick(rules, "STD", "medium"));
    }

    [Fact]
    public void Ties_go_to_the_lower_priority()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        RoutingCandidate[] rules = [new(Guid.NewGuid(), null, "medium", b, 3), new(Guid.NewGuid(), null, "medium", a, 1)];
        Assert.Equal(a, Routing.Pick(rules, "POL", "medium")!.TemplateId);
    }

    [Fact]
    public void Manager_alone_needs_an_independent_step()
    {
        Guid manager = Guid.NewGuid(), compliance = Guid.NewGuid();
        // The manager is the only approver of the only step.
        Assert.True(SodAdjustment.Needed(true, manager, [[manager]]));
        // An "any" step where the manager could decide for everyone, at every step.
        Assert.True(SodAdjustment.Needed(true, manager, [[manager, compliance], [manager]]));
        // Someone else must decide at some step: no adjustment.
        Assert.False(SodAdjustment.Needed(true, manager, [[manager], [compliance]]));
        // Policy off: never adjusted (decisions are flagged instead).
        Assert.False(SodAdjustment.Needed(false, manager, [[manager]]));
        // No manager, or no route.
        Assert.False(SodAdjustment.Needed(true, null, [[compliance]]));
        Assert.False(SodAdjustment.Needed(true, manager, []));
    }

    [Theory]
    [InlineData("=SUM(A1)", "'=SUM(A1)"), InlineData("+1", "'+1"), InlineData("a,b", "\"a,b\""), InlineData("say \"hi\"", "\"say \"\"hi\"\"\""),
     InlineData("plain", "plain"), InlineData(null, "")]
    public void Csv_cells_are_quoted_and_formulas_neutralised(string? input, string expected) => Assert.Equal(expected, ExceptionQueries.Csv(input));

    [Fact]
    public void Tags_are_trimmed_deduplicated_and_capped()
    {
        var tags = ExceptionCommands.Tags([" WAF rules ", "waf rules", "", "Monitoring", .. Enumerable.Range(0, 40).Select(i => $"t{i}")]);
        Assert.Equal("WAF rules", tags[0]);
        Assert.Equal("Monitoring", tags[1]);
        Assert.Equal(ExceptionCommands.MaxTags, tags.Length);
    }
}
