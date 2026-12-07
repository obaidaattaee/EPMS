using Epms.Modules.Iam.Contracts;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Pub.Domain;

namespace Epms.Modules.Pub.Tests;

/// <summary>M09 unit level: audience evaluation (include/exclude, descendants, Restricted rule, inactive people), blockers, silent rule, dates, undo window.</summary>
public sealed class AudienceTests
{
    private static readonly Guid RoleApprover = Guid.NewGuid();
    private static readonly Guid GroupContractors = Guid.NewGuid();
    private static readonly Guid Riyadh = Guid.NewGuid();

    private static PersonFacts P(string unit, string kind = "employee", string? title = "Officer", Guid? location = null, params Guid[] roles) =>
        new(Guid.NewGuid(), unit, title, location, kind, roles);

    private static readonly AudienceContext NoContext = new(new Dictionary<string, IReadOnlySet<string>>(), new Dictionary<Guid, IReadOnlySet<Guid>>());

    private static AudienceLine Inc(string attr, params string[] values) => new(AudienceEvaluator.Include, attr, values);
    private static AudienceLine Exc(string attr, params string[] values) => new(AudienceEvaluator.Exclude, attr, values);

    [Fact]
    public void Everyone_minus_interns_plus_contractor_group_matches_the_demo_arithmetic()
    {
        var people = new List<PersonFacts>();
        for (var i = 0; i < 40; i++) people.Add(P("OPS"));
        for (var i = 0; i < 4; i++) people.Add(P("OPS", "intern"));
        var contractors = Enumerable.Range(0, 3).Select(_ => P("IT", "external")).ToList();
        people.AddRange(contractors);
        people.Add(P("IT", "external")); // an external outside the group: not "everyone", not in the group
        var ctx = new AudienceContext(new Dictionary<string, IReadOnlySet<string>>(),
            new Dictionary<Guid, IReadOnlySet<Guid>> { [GroupContractors] = contractors.Select(c => c.Id).ToHashSet() });

        var r = AudienceEvaluator.Evaluate([Inc(AudienceAttributes.All), Exc(AudienceAttributes.EmploymentType, "intern"),
            Inc(AudienceAttributes.Group, GroupContractors.ToString())], people, ctx);

        Assert.Equal(44 - 4 + 3, r.Members.Count);
        Assert.Equal([44, -4, 3], r.Deltas);
        Assert.Equal(r.Members.Count, r.Deltas.Sum());
    }

    [Fact]
    public void Excludes_win_over_includes_whatever_the_order()
    {
        var intern = P("IT", "intern");
        var people = new List<PersonFacts> { intern, P("IT") };
        var a = AudienceEvaluator.Evaluate([Exc(AudienceAttributes.EmploymentType, "intern"), Inc(AudienceAttributes.OrgUnit, "IT")], people, NoContext);
        var b = AudienceEvaluator.Evaluate([Inc(AudienceAttributes.OrgUnit, "IT"), Exc(AudienceAttributes.EmploymentType, "intern")], people, NoContext);
        Assert.Single(a.Members);
        Assert.Equal(a.Members, b.Members);
        Assert.DoesNotContain(intern.Id, a.Members);
    }

    [Fact]
    public void Org_unit_includes_sub_units_only_when_asked()
    {
        var child = P("IT-SEC");
        var people = new List<PersonFacts> { P("IT"), child, P("FIN") };
        var ctx = new AudienceContext(new Dictionary<string, IReadOnlySet<string>> { ["IT"] = new HashSet<string> { "IT", "IT-SEC" } },
            new Dictionary<Guid, IReadOnlySet<Guid>>());
        Assert.Equal(2, AudienceEvaluator.Evaluate([Inc(AudienceAttributes.OrgUnit, "IT")], people, ctx).Members.Count);
        Assert.Single(AudienceEvaluator.Evaluate([new AudienceLine("include", AudienceAttributes.OrgUnit, ["IT"], false)], people, ctx).Members);
    }

    [Fact]
    public void Role_job_title_location_and_user_lines_match_their_attribute()
    {
        var approver = P("FIN", roles: RoleApprover);
        var analyst = P("FIN", title: "Risk Analyst");
        var riyadh = P("OPS", location: Riyadh);
        var named = P("CC");
        var people = new List<PersonFacts> { approver, analyst, riyadh, named, P("SAL") };
        Assert.Equal([approver.Id], AudienceEvaluator.Evaluate([Inc(AudienceAttributes.Role, RoleApprover.ToString())], people, NoContext).Members);
        Assert.Equal([analyst.Id], AudienceEvaluator.Evaluate([Inc(AudienceAttributes.JobTitle, "risk analyst")], people, NoContext).Members);
        Assert.Equal([riyadh.Id], AudienceEvaluator.Evaluate([Inc(AudienceAttributes.Location, Riyadh.ToString())], people, NoContext).Members);
        Assert.Equal([named.Id], AudienceEvaluator.Evaluate([Inc(AudienceAttributes.User, named.Id.ToString())], people, NoContext).Members);
    }

    [Fact]
    public void Everyone_leaves_external_people_out()
    {
        var external = P("PRC", "external");
        var r = AudienceEvaluator.Evaluate([Inc(AudienceAttributes.All)], [external, P("PRC")], NoContext);
        Assert.DoesNotContain(external.Id, r.Members);
        Assert.Single(r.Members);
    }

    [Fact]
    public void Contains_agrees_with_the_full_evaluation()
    {
        var people = Enumerable.Range(0, 30).Select(i => P(i % 3 == 0 ? "IT" : "OPS", i % 5 == 0 ? "intern" : "employee")).ToList();
        IReadOnlyList<AudienceLine> lines = [Inc(AudienceAttributes.OrgUnit, "IT"), Inc(AudienceAttributes.OrgUnit, "OPS"), Exc(AudienceAttributes.EmploymentType, "intern")];
        var all = AudienceEvaluator.Evaluate(lines, people, NoContext).Members;
        foreach (var p in people) Assert.Equal(all.Contains(p.Id), AudienceEvaluator.Contains(lines, p, NoContext));
    }

    [Fact]
    public void Restricted_documents_only_include_people_and_groups()
    {
        Assert.Equal("restricted_requires_explicit", AudienceEvaluator.Check([Inc(AudienceAttributes.OrgUnit, "IT")], "restricted"));
        Assert.Equal("restricted_requires_explicit", AudienceEvaluator.Check([Inc(AudienceAttributes.All)], "restricted"));
        Assert.Null(AudienceEvaluator.Check([Inc(AudienceAttributes.Group, Guid.NewGuid().ToString()), Exc(AudienceAttributes.OrgUnit, "IT")], "restricted"));
        Assert.Null(AudienceEvaluator.Check([Inc(AudienceAttributes.OrgUnit, "IT")], "internal"));
    }

    [Theory]
    [InlineData("include", "nope", "x", "audience_invalid")]
    [InlineData("maybe", "org_unit", "IT", "audience_invalid")]
    [InlineData("include", "group", "not-a-guid", "audience_invalid")]
    public void Malformed_lines_are_refused(string mode, string attr, string value, string code) =>
        Assert.Equal(code, AudienceEvaluator.Check([new AudienceLine(mode, attr, [value])], "internal"));

    [Fact]
    public void A_line_without_values_is_refused_except_everyone()
    {
        Assert.Equal("audience_value_required", AudienceEvaluator.Check([Inc(AudienceAttributes.OrgUnit)], "internal"));
        Assert.Null(AudienceEvaluator.Check([Inc(AudienceAttributes.All)], "internal"));
    }
}

public sealed class PublishGateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);

    private static PublishGate.Facts Ok() => new("approved", true, true, true, true, false, Now, Now, "major", false, true, false, 120, [], true, true, false);

    [Fact]
    public void A_complete_approved_version_has_no_blockers() => Assert.Empty(PublishGate.Blockers(Ok()));

    [Fact]
    public void Each_missing_prerequisite_is_a_blocker()
    {
        Assert.Contains("not_approved", PublishGate.Blockers(Ok() with { VersionStatus = "in_review" }));
        Assert.Contains("not_approved", PublishGate.Blockers(Ok() with { HasApprovalRecord = false }));
        Assert.Contains("review_date_missing", PublishGate.Blockers(Ok() with { HasReviewDate = false }));
        Assert.Contains("owner_missing", PublishGate.Blockers(Ok() with { HasOwner = false }));
        Assert.Contains("audience_required", PublishGate.Blockers(Ok() with { AudienceCount = 0 }));
        Assert.DoesNotContain("audience_required", PublishGate.Blockers(Ok() with { AudienceCount = 0, AttestationRequired = false }));
        Assert.Contains("translation_not_current:ar", PublishGate.Blockers(Ok() with { BlockingLanguages = ["ar"] }));
        Assert.Contains("already_scheduled", PublishGate.Blockers(Ok() with { LiveForVersion = true }));
        Assert.Contains("attestation_mandatory", PublishGate.Blockers(Ok() with { AttestationMandatory = true, AttestationRequired = false }));
    }

    [Fact]
    public void Silent_is_only_for_minor_versions()
    {
        Assert.Contains("silent_major_not_allowed", PublishGate.Blockers(Ok() with { Silent = true }));
        Assert.Empty(PublishGate.Blockers(Ok() with { Silent = true, ChangeClass = "minor" }));
    }

    [Fact]
    public void A_schedule_needs_a_future_time()
    {
        Assert.Contains("effective_date_missing", PublishGate.Blockers(Ok() with { Scheduled = true, EffectiveAt = null }));
        Assert.Contains("effective_date_past", PublishGate.Blockers(Ok() with { Scheduled = true, EffectiveAt = Now.AddMinutes(-1) }));
        Assert.Empty(PublishGate.Blockers(Ok() with { Scheduled = true, EffectiveAt = Now.AddDays(8) }));
    }

    [Theory]
    [InlineData(500, false)]
    [InlineData(501, true)]
    [InlineData(2472, true)]
    [InlineData(120, false)]
    public void Mass_confirmation_starts_above_500(int count, bool needed) => Assert.Equal(needed, PublishGate.NeedsMassConfirm(count));

    [Theory]
    [InlineData(0, 60)]
    [InlineData(150, 60)]
    [InlineData(600, 180)]
    [InlineData(601, 240)]
    public void Reading_time_is_200_words_a_minute(int words, int seconds) => Assert.Equal(seconds, PublishGate.ReadingSeconds(words));

    [Fact]
    public void Acknowledge_by_adds_calendar_days() =>
        Assert.Equal(new DateOnly(2026, 12, 29), PublishGate.AcknowledgeBy(new DateOnly(2026, 12, 15), 14));

    [Fact]
    public void The_undo_window_is_ten_minutes()
    {
        var until = UndoWindow.Until(Now);
        Assert.Equal(Now.AddMinutes(10), until);
        Assert.True(UndoWindow.IsOpen(until, Now.AddMinutes(7)));
        Assert.False(UndoWindow.IsOpen(until, Now.AddMinutes(10)));
    }
}
