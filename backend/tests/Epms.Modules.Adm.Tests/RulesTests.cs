using System.Globalization;
using System.Text.Json.Nodes;
using Epms.Modules.Adm.Application;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Adm.Domain;

namespace Epms.Modules.Adm.Tests;

public sealed class IdPatternTests
{
    [Theory]
    [InlineData("{TYPE}-{DEPT}-{####}", null)]
    [InlineData("SOP-{DEPT}-{####}", null)]
    [InlineData("{TYPE}-{YYYY}-{######}", null)]
    [InlineData("", "required")]
    [InlineData("{TYPE}-{DEPT}", "pattern_needs_number")]
    [InlineData("{TYPE}-{###}-{####}", "pattern_one_number")]
    [InlineData("{TYPE}-{OWNER}-{####}", "pattern_unknown_token")]
    [InlineData("{TYPE} {####}", "pattern_invalid_chars")]
    [InlineData("pol-{####}", "pattern_invalid_chars")]
    [InlineData("{TYPE}-{##}", "pattern_unknown_token")]
    [InlineData("{TYPE}-{DEPT}-{####}-ABCDEFGHIJKLMNOPQRSTUVWXYZ", "pattern_too_long")]
    public void Validates_patterns(string pattern, string? error) => Assert.Equal(error, IdPattern.Validate(pattern));

    [Fact]
    public void Formats_codes_and_scopes_counters_by_year_only_when_shown()
    {
        Assert.Equal("POL-IT-0016", IdPattern.Format("POL-{DEPT}-{####}", "POL", "IT", 2026, 16));
        Assert.Equal("SOP-HR-2027-000042", IdPattern.Format("{TYPE}-{DEPT}-{YYYY}-{######}", "SOP", "HR", 2027, 42));
        Assert.Equal("IT", IdPattern.ScopeKey("{TYPE}-{DEPT}-{####}", "IT", 2027));
        Assert.Equal("IT|2027", IdPattern.ScopeKey("{TYPE}-{DEPT}-{YYYY}-{####}", "IT", 2027));
        Assert.Equal("POL-IT-12345", IdPattern.Format("POL-{DEPT}-{####}", "POL", "IT", 2026, 12345)); // grows past the padding
    }
}

public sealed class WorkingCalendarTests
{
    private static readonly WorkingCalendar Ksa2027 = new(WorkingCalendar.SundayToThursday,
    [
        new(new(2027, 2, 22), new(2027, 2, 22), false), new(new(2027, 3, 20), new(2027, 3, 23), false),
        new(new(2027, 5, 26), new(2027, 5, 29), false), new(new(2027, 9, 23), new(2027, 9, 23), false),
    ]);

    /// <summary>The working-day table for product-owner sign-off (M02 §13). Sun–Thu week, 2027 KSA holidays; the start day is never counted.</summary>
    [Theory]
    [InlineData("2027-03-18", 3, "2027-03-28")] // acceptance: Thu + 3 across Eid al-Fitr = Sun 28 Mar
    [InlineData("2027-03-18", 0, "2027-03-18")]
    [InlineData("2027-03-18", 1, "2027-03-24")]
    [InlineData("2027-02-21", 1, "2027-02-23")] // Founding Day Monday skipped
    [InlineData("2027-02-18", 2, "2027-02-23")]
    [InlineData("2027-05-25", 1, "2027-05-30")] // Eid al-Adha
    [InlineData("2027-09-22", 1, "2027-09-26")] // National Day Thursday
    [InlineData("2027-09-22", 5, "2027-09-30")]
    [InlineData("2026-12-03", 1, "2026-12-06")] // Thursday → Sunday
    [InlineData("2026-12-03", 5, "2026-12-10")]
    [InlineData("2026-12-31", 10, "2027-01-14")] // across the year end
    [InlineData("2027-03-28", -3, "2027-03-18")] // backwards across Eid
    [InlineData("2027-01-01", 1, "2027-01-03")] // starting on a Friday
    [InlineData("2027-01-02", -1, "2026-12-31")]
    [InlineData("2027-05-20", 10, "2027-06-07")]
    public void Adds_working_days(string start, int days, string expected) =>
        Assert.Equal(DateOnly.Parse(expected, CultureInfo.InvariantCulture), Ksa2027.AddWorkingDays(DateOnly.Parse(start, CultureInfo.InvariantCulture), days));

    [Fact]
    public void Weekend_and_holidays_are_not_working_days()
    {
        Assert.False(Ksa2027.IsWorkingDay(new(2027, 3, 19))); // Friday
        Assert.False(Ksa2027.IsWorkingDay(new(2027, 3, 21))); // Eid (Sunday)
        Assert.True(Ksa2027.IsWorkingDay(new(2027, 3, 24)));
        Assert.Equal([DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday], WorkingCalendar.DaysOf(31));
        Assert.Equal(31, WorkingCalendar.MaskOf(WorkingCalendar.DaysOf(31)));
    }

    [Fact]
    public void Hijri_recurring_holiday_moves_with_the_hijri_year()
    {
        var hijri = new UmAlQuraCalendar();
        var first = DateOnly.FromDateTime(hijri.ToDateTime(1447, 10, 1, 0, 0, 0, 0));
        var cal = new WorkingCalendar(WorkingCalendar.SundayToThursday, [new(first, first.AddDays(2), true)]);
        var next = DateOnly.FromDateTime(hijri.ToDateTime(1448, 10, 1, 0, 0, 0, 0));
        Assert.True(cal.IsHoliday(next));
        Assert.True(cal.IsHoliday(next.AddDays(2)));
        Assert.False(cal.IsHoliday(next.AddDays(3)));
        Assert.False(cal.IsHoliday(first.AddDays(354 + 30))); // not on the Gregorian anniversary drift
    }
}

public sealed class DateDisplayTests
{
    [Fact]
    public void Formats_gregorian_and_hijri_in_both_languages()
    {
        var d = new DateOnly(2026, 12, 3);
        Assert.Equal("Thu 3 Dec 2026 · 23 Jumada II 1448", DateDisplay.Format(d, "en", "both"));
        Assert.Equal("Thu 3 Dec 2026", DateDisplay.Format(d, "en", "gregorian"));
        Assert.Equal("23 جمادى الآخرة 1448هـ", DateDisplay.Format(d, "ar", "hijri"));
        Assert.StartsWith("الخميس 3 ديسمبر 2026", DateDisplay.Format(d, "ar", "both"));
    }
}

public sealed class ContrastTests
{
    [Fact]
    public void Default_brand_colour_passes_on_white_and_its_dark_tint_passes_on_the_dark_surface()
    {
        Assert.True(Contrast.Ratio("#00684A", Contrast.White) >= 4.5);
        var dark = Contrast.DarkVariant("#00684A");
        Assert.True(Contrast.Ratio(dark, Contrast.DarkSurface) >= 4.5);
        Assert.All(Contrast.Palette, c => Assert.True(Contrast.Ratio(c, Contrast.White) >= 4.5, c));
    }

    [Fact]
    public void Light_colours_fail_and_ratio_is_symmetric()
    {
        Assert.True(Contrast.Ratio("#66CCAA", Contrast.White) < 4.5);
        Assert.Equal(21, Math.Round(Contrast.Ratio("#000000", "#FFFFFF"), 1));
        Assert.Equal(Contrast.Ratio("#123456", "#ABCDEF"), Contrast.Ratio("#ABCDEF", "#123456"), 10);
        Assert.False(Contrast.IsHex("00684A"));
        Assert.False(Contrast.IsHex("#00684G"));
    }
}

public sealed class YamlDiffTests
{
    [Fact]
    public void Renders_sorted_yaml_and_marks_changed_lines()
    {
        var before = """{"steps":[{"target":"line_manager","offsetDays":7}],"repeatEveryDays":3}""";
        var after = """{"repeatEveryDays":3,"steps":[{"offsetDays":5,"target":"line_manager"}]}""";
        Assert.Equal(["repeatEveryDays: 3", "steps:", "  - {offsetDays: 7, target: line_manager}"], YamlDiff.ToLines(before));
        var diff = YamlDiff.Diff(YamlDiff.ToLines(before), YamlDiff.ToLines(after));
        Assert.Equal([' ', ' ', '-', '+'], diff.Select(l => l.Op));
        Assert.Equal("  - {offsetDays: 5, target: line_manager}", diff[^1].Text);
    }

    [Fact]
    public void Quotes_ambiguous_strings_and_marks_deletion()
    {
        Assert.Equal(["primary: \"#00684A\"", "flag: \"true\""], YamlDiff.ToLines("""{"primary":"#00684A","flag":"true"}""").OrderByDescending(x => x).ToList());
        Assert.Equal(["deleted: true"], YamlDiff.ToLines(null));
        Assert.Equal(["tags: []"], YamlDiff.ToLines("""{"tags":[]}"""));
    }
}

public sealed class ReminderRulesTests
{
    private static StepInput S(int o, string a, string t) => new(o, "due", a, t);

    [Fact]
    public void Seeded_rule_sets_are_valid()
    {
        foreach (var p in new[]
        {
            new[] { S(-3, "remind", "assignee"), S(0, "remind", "assignee"), S(7, "escalate", "line_manager"), S(14, "escalate", "department_head") },
            new[] { S(-30, "remind", "requester"), S(0, "flag", "register_flag") },
        })
            Assert.Empty(ReminderRules.Validate(p, 3, 14, 12));
    }

    [Fact]
    public void Rejects_bad_steps()
    {
        var errors = ReminderRules.Validate(
        [
            S(-1, "escalate", "line_manager"), S(0, "remind", "ceo"), S(1, "shout", "owner"), S(-2, "flag", "register_flag"),
            S(3, "remind", "owner"), S(3, "remind", "owner"), new(1, "assigned", "remind", "owner"), S(400, "remind", "owner"),
        ], 0, 0, 61);
        Assert.Contains("escalation_before_due", errors["steps[0]"]);
        Assert.Contains("unknown_target", errors["steps[1]"]);
        Assert.Contains("unknown_action", errors["steps[2]"]);
        Assert.Contains("escalation_before_due", errors["steps[3]"]);
        Assert.False(errors.ContainsKey("steps[4]"));
        Assert.Contains("duplicate_step", errors["steps[5]"]);
        Assert.Contains("unknown_anchor", errors["steps[6]"]);
        Assert.Contains("offset_out_of_range", errors["steps[7]"]);
        Assert.True(errors.ContainsKey("repeatEveryDays") && errors.ContainsKey("defaultDueDays") && errors.ContainsKey("maxMonths"));
    }

    [Fact]
    public void Schedule_spreads_steps_and_repeats_until_the_first_escalation()
    {
        var cal = new FixedCalendar();
        var steps = new[] { new ReminderStep(-3, "due", "remind", "assignee"), new ReminderStep(0, "due", "remind", "assignee"),
            new ReminderStep(7, "due", "escalate", "line_manager") };
        var due = new DateOnly(2027, 3, 18);
        var s = TimeRuleHandlers.Schedule(steps, 3, false, due, cal);
        Assert.Equal(new DateOnly(2027, 3, 15), s[0].Date);
        Assert.Contains(s, x => x.Step.Action == "escalate" && x.Date == new DateOnly(2027, 3, 25));
        Assert.Contains(s, x => x.Repeat);
        Assert.Equal(s.OrderBy(x => x.Date).Select(x => x.Date), s.Select(x => x.Date));
    }

    private sealed class FixedCalendar : Epms.Kernel.Time.ICalendar
    {
        public TimeZoneInfo TimeZone => TimeZoneInfo.Utc;
        public DateTimeOffset ToTenantTime(DateTimeOffset utc) => utc;
        public DateOnly Today => new(2027, 3, 1);
        public bool IsWorkingDay(DateOnly day) => day.DayOfWeek is not (DayOfWeek.Friday or DayOfWeek.Saturday);
        public DateOnly AddWorkingDays(DateOnly start, int days) => new WorkingCalendar(31, []).AddWorkingDays(start, days);
    }
}

public sealed class MetadataRulesTests
{
    private static readonly FieldRule[] Fields =
    [
        new("regulatory_reference", "Regulatory reference", "المرجع التنظيمي", MetadataFieldTypes.Text, true, []),
        new("risk_rating", "Risk rating", "تصنيف المخاطر", MetadataFieldTypes.SingleSelect, true, ["low", "high"]),
        new("tags", "Tags", "الوسوم", MetadataFieldTypes.MultiSelect, false, ["a", "b"]),
        new("score", "Score", "الدرجة", MetadataFieldTypes.Number, false, []),
        new("applies_from", "Applies from", "يسري من", MetadataFieldTypes.Date, false, []),
        new("owner", "Owner", "المالك", MetadataFieldTypes.User, false, []),
        new("unit", "Unit", "الإدارة", MetadataFieldTypes.OrgUnit, false, []),
    ];

    [Fact]
    public void Valid_values_pass()
    {
        var values = JsonNode.Parse("""
            {"regulatory_reference":"NCA ECC 2-1","risk_rating":"high","tags":["a","b"],"score":4.5,"applies_from":"2027-01-01",
             "owner":"01a2419a-f2b9-741f-bd7c-d2389ded0349","unit":"FIN"}
            """)!.AsObject();
        Assert.Empty(MetadataRules.Validate(Fields, values));
    }

    [Fact]
    public void Each_type_reports_its_own_bilingual_error()
    {
        var values = JsonNode.Parse("""
            {"risk_rating":"medium","tags":["c"],"score":"many","applies_from":"01/02/2027","owner":"sara","unit":"finance","extra":1}
            """)!.AsObject();
        var errors = MetadataRules.Validate(Fields, values).ToDictionary(e => e.Key);
        Assert.Equal("required", errors["regulatory_reference"].Code);
        Assert.Equal("المرجع التنظيمي مطلوب.", errors["regulatory_reference"].MessageAr);
        Assert.Equal("unknown_field", errors["extra"].Code);
        foreach (var k in new[] { "risk_rating", "tags", "score", "applies_from", "owner", "unit" })
        {
            Assert.StartsWith("invalid", errors[k].Code);
            Assert.False(string.IsNullOrWhiteSpace(errors[k].MessageEn));
            Assert.False(string.IsNullOrWhiteSpace(errors[k].MessageAr));
        }
    }
}

public sealed class OrgTreeAndLogoTests
{
    [Fact]
    public void Detects_cycles_and_depth()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        var parents = new Dictionary<Guid, Guid?> { [a] = null, [b] = a, [c] = b };
        Assert.True(OrgTree.WouldCycle(a, c, parents));
        Assert.True(OrgTree.WouldCycle(a, a, parents));
        Assert.False(OrgTree.WouldCycle(c, a, parents));
        Assert.Equal(3, OrgTree.Depth(new Dictionary<string, string?> { ["EXE"] = null, ["FIN"] = "EXE", ["TRS"] = "FIN", ["HR"] = "EXE" }));
        Assert.Equal("remote-work", OrgTree.TagValue("  Remote Work "));
    }

    [Fact]
    public void Logo_sniffer_checks_bytes_not_names()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13];
        Assert.True(LogoSniffer.Matches(png, "image/png"));
        Assert.False(LogoSniffer.Matches("GIF89a..."u8.ToArray(), "image/png"));
        Assert.True(LogoSniffer.Matches("<svg xmlns=\"http://www.w3.org/2000/svg\"><rect/></svg>"u8.ToArray(), "image/svg+xml"));
        Assert.True(LogoSniffer.Matches("﻿\n<?xml version=\"1.0\"?><svg></svg>"u8.ToArray(), "image/svg+xml"));
        Assert.False(LogoSniffer.Matches("<svg><script>alert(1)</script></svg>"u8.ToArray(), "image/svg+xml"));
        Assert.False(LogoSniffer.Matches("<svg onload=\"x()\"></svg>"u8.ToArray(), "image/svg+xml"));
        Assert.False(LogoSniffer.Matches("<html><svg></svg></html>"u8.ToArray(), "image/svg+xml"));
        Assert.False(LogoSniffer.Matches(png, "image/jpeg"));
    }
}

public sealed class RollbackSummaryTests
{
    [Theory]
    [InlineData("Reminder rules updated (attestation)", "Reminder rules updated (attestation)")]
    [InlineData("Rolled back to v13: Reminder rules updated (attestation)", "Reminder rules updated (attestation)")]
    [InlineData("Rolled back to v25: Rolled back to v23: Branding updated", "Branding updated")]
    [InlineData("استرجاع الإصدار 15: استرجاع الإصدار 13: تحديث قواعد التذكير", "تحديث قواعد التذكير")]
    public void A_rollback_of_a_rollback_names_the_original_change_once(string summary, string expected) =>
        Assert.Equal(expected, ConfigHistory.RootSummary(summary));
}
