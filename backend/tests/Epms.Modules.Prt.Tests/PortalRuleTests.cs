using Epms.Kernel.Tasks;
using Epms.Modules.Prt.Domain;

namespace Epms.Modules.Prt.Tests;

public class PortalRuleTests
{
    private static StatCandidate S(string key, bool available = true) => new(key, available, 1, "/", "t-navy");

    [Fact]
    public void Stats_follow_the_priority_order_and_stop_at_four()
    {
        // Built out of order: the rule sorts by priority.
        var all = new[] { S("done_year"), S("team"), S("overdue"), S("drafts"), S("publish"), S("approve"), S("attest"), S("campaigns") };
        Assert.Equal(["attest", "approve", "publish", "drafts"], PortalRules.SelectStats(all).Select(s => s.Key));
    }

    [Fact]
    public void Stats_skip_what_the_role_doesnt_have()
    {
        // Employee: acknowledgments, overdue, done this year.
        var employee = new[] { S("attest"), S("approve", false), S("publish", false), S("overdue"), S("done_year") };
        Assert.Equal(["attest", "overdue", "done_year"], PortalRules.SelectStats(employee).Select(s => s.Key));
        // Manager: team completion makes the cut before campaigns and done this year.
        var manager = new[] { S("attest"), S("overdue"), S("team"), S("campaigns"), S("done_year") };
        Assert.Equal(["attest", "overdue", "team", "campaigns"], PortalRules.SelectStats(manager).Select(s => s.Key));
    }

    [Theory]
    [InlineData(4, "evening")]
    [InlineData(5, "morning")]
    [InlineData(11, "morning")]
    [InlineData(12, "afternoon")]
    [InlineData(16, "afternoon")]
    [InlineData(17, "evening")]
    [InlineData(23, "evening")]
    public void Greeting_follows_the_time_of_day(int hour, string expected) => Assert.Equal(expected, PortalRules.Greeting(hour));

    [Theory]
    [InlineData("Sara Al-Qahtani", "Sara")]
    [InlineData("Dr. Huda Al-Saud", "Dr. Huda Al-Saud")]
    [InlineData("Eng. Faisal Al-Mutairi", "Eng. Faisal Al-Mutairi")]
    [InlineData("سارة القحطاني", "سارة")]
    [InlineData("د. هدى آل سعود", "د. هدى آل سعود")]
    [InlineData("  Noura  ", "Noura")]
    public void Greeting_name_is_the_first_name_unless_a_title_leads(string display, string expected) => Assert.Equal(expected, PortalRules.GreetingName(display));

    private static TaskItem T(string key, string status, int? dueDays, string type = TaskTypes.Attest) =>
        new(key, type, Guid.NewGuid(), "X", "Title", null, null, null, dueDays is { } d ? new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero).AddDays(d) : null,
            status, "pen-line", "t-navy", "/", "read");

    [Fact]
    public void Feed_sorts_overdue_first_then_by_due_date_with_no_date_last()
    {
        var sorted = PortalRules.Sort([T("a", "open", 5), T("b", "overdue", -1), T("c", "open", null), T("d", "due_soon", 1), T("e", "overdue", -3)]);
        Assert.Equal(["e", "b", "d", "a", "c"], sorted.Select(i => i.Key));
    }

    [Fact]
    public void Tabs_list_all_then_only_types_with_rows_in_tab_order()
    {
        var tabs = PortalRules.Tabs([T("p", "open", 1, TaskTypes.Publish), T("a", "open", 1), T("b", "open", 2), T("w", "open", 2, TaskTypes.Approve)]);
        Assert.Equal([("all", 4), ("attest", 2), ("approve", 1), ("publish", 1)], tabs);
        Assert.Equal([("all", 0)], PortalRules.Tabs([]));
    }

    [Theory]
    [InlineData(7, 12, 58)]
    [InlineData(1, 8, 13)]
    [InlineData(0, 0, 0)]
    [InlineData(5, 5, 100)]
    public void Ring_percent_rounds_half_away_from_zero(int done, int total, int pct) => Assert.Equal(pct, PortalRules.Pct(done, total));

    [Fact]
    public void Question_rules_validate_length_and_detect_the_language()
    {
        Assert.Equal("required", QuestionRules.BodyError("  "));
        Assert.Equal("too_short", QuestionRules.BodyError("hi"));
        Assert.Equal("too_long", QuestionRules.BodyError(new string('x', 2001)));
        Assert.Null(QuestionRules.BodyError("Is USB allowed?"));
        Assert.Equal("required", QuestionRules.AnswerError(null));
        Assert.Equal("too_long", QuestionRules.AnswerError(new string('x', 4001)));
        Assert.Equal("ar", QuestionRules.LanguageOf("هل يسمح باستخدام USB؟"));
        Assert.Equal("en", QuestionRules.LanguageOf("Does 3.3 apply to USB drives?"));
    }
}
