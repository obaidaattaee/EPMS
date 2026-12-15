using System.Text;
using ClosedXML.Excel;
using Epms.Kernel.Api;
using Epms.Modules.Rpt.Application;
using Epms.Modules.Rpt.Contracts;
using Epms.Modules.Rpt.Domain;

namespace Epms.Modules.Rpt.Tests;

/// <summary>M17 unit tests: the compliance-index formula and weights, period windows in tenant time, schedule cadence, scope predicates, dataset
/// validation and the export renderer's CSV/XLSX structure and HTML safety.</summary>
public sealed class ReportingRuleTests
{
    private static readonly TimeZoneInfo Riyadh = TimeZoneInfo.FindSystemTimeZoneById("Asia/Riyadh");

    [Fact]
    public void Index_is_the_weighted_sum_rounded_once()
    {
        // 80 × .40 + 86 × .25 + 75 × .25 + 94 × .10 = 32 + 21.5 + 18.75 + 9.4 = 81.65 → 82
        Assert.Equal(82, ComplianceIndex.Compute(IndexWeights.Default, new IndexComponents(80, 86, 75, 94)));
        // Independent check with other weights: 50/20/20/10 → 40 + 17.2 + 15 + 9.4 = 81.6 → 82; 100 attestation only → 80
        Assert.Equal(82, ComplianceIndex.Compute(new IndexWeights(50, 20, 20, 10), new IndexComponents(80, 86, 75, 94)));
        Assert.Equal(80, ComplianceIndex.Compute(new IndexWeights(100, 0, 0, 0), new IndexComponents(80, 86, 75, 94)));
        Assert.Equal(83, ComplianceIndex.Compute(IndexWeights.Default, new IndexComponents(82.5, 86, 75, 94)));
    }

    [Theory]
    [InlineData(40, 25, 25, 10, true)]
    [InlineData(50, 20, 20, 10, true)]
    [InlineData(100, 0, 0, 0, true)]
    [InlineData(40, 25, 25, 11, false)]
    [InlineData(50, 50, 10, -10, false)]
    [InlineData(101, 0, 0, -1, false)]
    public void Weights_must_total_100(int a, int r, int c, int s, bool ok) => Assert.Equal(ok, new IndexWeights(a, r, c, s).IsValid);

    [Fact]
    public void Rates_and_percentages()
    {
        Assert.Equal(0, ComplianceIndex.Pct(5, 0));
        Assert.Equal(67, ComplianceIndex.Pct(2, 3));
        Assert.Equal(50, ComplianceIndex.Pct(1, 2));
        Assert.Equal(0, ComplianceIndex.Rate(3, 0));
    }

    [Fact]
    public void Ytd_starts_on_1_January_local_time()
    {
        // 31 Dec 22:30 UTC is already 1 Jan 01:30 in Riyadh: YTD starts on the new local year (00:00 +03 = 21:00 UTC on 31 Dec).
        var now = new DateTimeOffset(2026, 12, 31, 22, 30, 0, TimeSpan.Zero);
        var p = ReportPeriod.Resolve("ytd", null, null, Riyadh, now);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 21, 0, 0, TimeSpan.Zero), p.From.ToUniversalTime());
        Assert.Equal(now, p.To);
        var before = ReportPeriod.Resolve("ytd", null, null, Riyadh, new DateTimeOffset(2026, 12, 31, 20, 0, 0, TimeSpan.Zero));
        Assert.Equal(new DateTimeOffset(2025, 12, 31, 21, 0, 0, TimeSpan.Zero), before.From.ToUniversalTime());
    }

    [Fact]
    public void Quarter_30d_custom_and_previous_window()
    {
        var now = new DateTimeOffset(2026, 11, 15, 9, 0, 0, TimeSpan.Zero);
        var q = ReportPeriod.Resolve("qtr", null, null, Riyadh, now);
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.FromHours(3)), q.From);
        var d30 = ReportPeriod.Resolve("30d", null, null, Riyadh, now);
        Assert.Equal(TimeSpan.FromDays(30), d30.Length);
        Assert.Equal(d30.From, d30.Previous().To);
        Assert.Equal(d30.Length, d30.Previous().Length);
        var c = ReportPeriod.Resolve("custom", new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31), Riyadh, now);
        Assert.Equal(new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.FromHours(3)), c.To);
        Assert.Equal("ytd", ReportPeriod.Resolve(null, null, null, Riyadh, now).Key);
        var months = ReportPeriod.LastMonths(now, Riyadh);
        Assert.Equal(12, months.Count);
        Assert.Equal(new DateOnly(2025, 12, 1), months[0]);
        Assert.Equal(new DateOnly(2026, 11, 1), months[^1]);
    }

    [Fact]
    public void Weekly_and_monthly_cadence_fire_at_local_time()
    {
        // Sunday 08:00 Riyadh = 05:00 UTC. From Saturday 14 Nov 2026 the next run is Sunday 15 Nov.
        var sat = new DateTimeOffset(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);
        var next = Cadence.NextRun(Cadence.Weekly, 0, null, new TimeOnly(8, 0), Riyadh, sat);
        Assert.Equal(new DateTimeOffset(2026, 11, 15, 5, 0, 0, TimeSpan.Zero), next);
        // Exactly at the run time, the next one is a week later.
        Assert.Equal(next.AddDays(7), Cadence.NextRun(Cadence.Weekly, 0, null, new TimeOnly(8, 0), Riyadh, next));
        var monthly = Cadence.NextRun(Cadence.Monthly, null, 1, new TimeOnly(8, 0), Riyadh, sat);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 5, 0, 0, TimeSpan.Zero), monthly);
        Assert.Equal(Cadence.Window(next), Cadence.Window(next));
        Assert.NotEqual(Cadence.Window(next), Cadence.Window(next.AddDays(7)));
    }

    [Fact]
    public void Scope_predicates_filter_by_team_owner_or_self()
    {
        var me = Guid.NewGuid();
        var org = new ReportScope(ReportScopes.Org, me, [], "en");
        var team = new ReportScope(ReportScopes.Team, me, [Guid.NewGuid()], "en");
        var own = new ReportScope(ReportScopes.Own, me, [], "en");
        var self = new ReportScope(ReportScopes.Self, me, [], "en");
        var cases = new ReportScope(ReportScopes.Cases, me, [], "en");
        Assert.Equal("true", RptSql.Att(org));
        Assert.Equal("a.user_id = ANY(@team)", RptSql.Att(team));
        Assert.Contains("od.owner_id = @me", RptSql.Att(own));
        Assert.Equal("a.user_id = @me", RptSql.Att(self));
        Assert.Equal("false", RptSql.Att(cases));
        Assert.Equal("d.owner_id = ANY(@team)", RptSql.Doc(team));
        Assert.Equal("d.owner_id = @me", RptSql.Doc(own));
        Assert.Equal("false", RptSql.Doc(self));
        Assert.Equal("w.assignee_id = ANY(@team)", RptSql.Step(team));
        Assert.Equal("false", RptSql.Feed(cases));
    }

    [Fact]
    public void Dataset_registry_refuses_unknown_sources_groups_and_fields()
    {
        var def = DatasetRegistry.Validate(new DatasetQuery("attestations", "department", ["assigned", "completed", "overdue", "rate"]));
        Assert.Equal("attestations", def.Key);
        Assert.Equal("unknown_source", Assert.Throws<EpmsProblemException>(() => DatasetRegistry.Validate(new DatasetQuery("salaries", "department", ["x"]))).Code);
        Assert.Equal("unknown_group_by", Assert.Throws<EpmsProblemException>(() => DatasetRegistry.Validate(new DatasetQuery("attestations", "rate", ["assigned"]))).Code);
        Assert.Equal("unknown_field", Assert.Throws<EpmsProblemException>(() => DatasetRegistry.Validate(new DatasetQuery("attestations", "department", ["salary"]))).Code);
        Assert.Equal("fields_required", Assert.Throws<EpmsProblemException>(() => DatasetRegistry.Validate(new DatasetQuery("documents", "type", []))).Code);
        // Every dataset has at least one group-by and one measure, with labels in both languages.
        Assert.All(DatasetRegistry.All, d =>
        {
            Assert.Contains(d.Fields, f => f.Groupable);
            Assert.Contains(d.Fields, f => f.Measure);
            Assert.All(d.Fields, f => { Assert.False(string.IsNullOrWhiteSpace(f.LabelEn)); Assert.False(string.IsNullOrWhiteSpace(f.LabelAr)); });
        });
    }

    private static ExportDocument Doc(string lang = "en") => new("Exceptions", lang, [("Scope", "All departments"), ("Period", "Year to date")],
    [
        new ExportTable("by_risk", ["level", "count"], [["low", 3], ["high", 1]]),
        new ExportTable("bubbles", ["code", "title"], [["EXC-0001", "Plugins, \"design\" team"], ["EXC-0002", null]]),
    ]);

    [Fact]
    public void Csv_has_a_bom_one_block_per_table_and_quoted_cells()
    {
        var bytes = ExportRenderer.Csv(Doc());
        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]);
        var text = Encoding.UTF8.GetString(bytes[3..]);
        Assert.Contains("by_risk\r\nlevel,count\r\nlow,3\r\nhigh,1\r\n", text, StringComparison.Ordinal);
        Assert.Contains("EXC-0001,\"Plugins, \"\"design\"\" team\"\r\n", text, StringComparison.Ordinal);
        var single = Encoding.UTF8.GetString(ExportRenderer.Csv(Doc() with { Tables = [Doc().Tables[0]] })[3..]);
        Assert.StartsWith("level,count\r\n", single, StringComparison.Ordinal);
    }

    [Fact]
    public void Xlsx_has_one_sheet_per_widget_and_a_filters_sheet()
    {
        using var wb = new XLWorkbook(new MemoryStream(ExportRenderer.Xlsx(Doc())));
        Assert.Equal(["by_risk", "bubbles", "Filters"], wb.Worksheets.Select(w => w.Name).ToArray());
        Assert.Equal("level", wb.Worksheet("by_risk").Cell(1, 1).GetString());
        Assert.Equal(3, wb.Worksheet("by_risk").Cell(2, 2).GetDouble());
        Assert.Equal("Scope", wb.Worksheet("Filters").Cell(1, 1).GetString());
        using var ar = new XLWorkbook(new MemoryStream(ExportRenderer.Xlsx(Doc("ar"))));
        Assert.True(ar.Worksheet(1).RightToLeft);
        Assert.Contains(ar.Worksheets, w => w.Name == "عوامل التصفية");
    }

    [Theory]
    [InlineData("#00684A", "#00684A")]
    [InlineData("#abcdef", "#abcdef")]
    [InlineData("red;background:url(http://169.254.169.254/)", ExportRenderer.DefaultColor)]
    [InlineData("#00684A;}</style><script>x()</script>", ExportRenderer.DefaultColor)]
    [InlineData("#12345g", ExportRenderer.DefaultColor)]
    [InlineData("", ExportRenderer.DefaultColor)]
    [InlineData(null, ExportRenderer.DefaultColor)]
    public void Brand_colour_in_the_pdf_css_is_a_plain_hex_or_the_default(string? input, string expected) => Assert.Equal(expected, ExportRenderer.SafeColor(input));

    [Fact]
    public void Formula_cells_are_neutralised_in_csv_and_xlsx_but_numbers_are_not()
    {
        var doc = new ExportDocument("x", "en", [("=cmd", "@SUM(A1)")],
            [new ExportTable("t", ["=HYPERLINK(\"http://evil\")", "n"], [["=1+1", -3], ["+44 20", 4.5m], ["-x", null], ["@a", 1], ["\tz", 2], ["plain", 0]])]);
        var csv = Encoding.UTF8.GetString(ExportRenderer.Csv(doc)[3..]);
        Assert.Contains("'=1+1,-3\r\n", csv, StringComparison.Ordinal);
        Assert.Contains("'+44 20,4.5\r\n", csv, StringComparison.Ordinal);
        Assert.Contains("'-x,\r\n", csv, StringComparison.Ordinal);
        Assert.Contains("'@a,1\r\n", csv, StringComparison.Ordinal);
        Assert.Contains("'\tz,2\r\n", csv, StringComparison.Ordinal);
        Assert.Contains("plain,0\r\n", csv, StringComparison.Ordinal);
        Assert.StartsWith("\"'=HYPERLINK(\"\"http://evil\"\")\",n", csv, StringComparison.Ordinal);
        using var wb = new XLWorkbook(new MemoryStream(ExportRenderer.Xlsx(doc)));
        var ws = wb.Worksheet("t");
        // XLSX text cells are never formulas; the leading apostrophe is kept as text or as Excel's quote prefix.
        static bool Neutral(IXLCell c, string v) => !c.HasFormula && c.DataType == XLDataType.Text
            && (c.GetString() == "'" + v || (c.GetString() == v && c.Style.IncludeQuotePrefix));
        Assert.True(Neutral(ws.Cell(2, 1), "=1+1"));
        Assert.True(Neutral(ws.Cell(1, 1), "=HYPERLINK(\"http://evil\")"));
        Assert.True(Neutral(wb.Worksheet("Filters").Cell(1, 1), "=cmd"));
        Assert.Equal(-3, ws.Cell(2, 2).GetDouble());
        Assert.Equal("'=x", Epms.Kernel.Imports.CellSafety.Neutralize("=x"));
        Assert.Equal("", Epms.Kernel.Imports.CellSafety.Neutralize(null));
    }

    [Fact]
    public void Export_cells_use_invariant_formats()
    {
        Assert.Equal("2026-03-01", ExportRenderer.Cell(new DateOnly(2026, 3, 1)));
        Assert.Equal("2026-03-01 08:00", ExportRenderer.Cell(new DateTimeOffset(2026, 3, 1, 11, 0, 0, TimeSpan.FromHours(3))));
        Assert.Equal("4.5", ExportRenderer.Cell(4.5m));
        Assert.Equal("", ExportRenderer.Cell(null));
    }
}
