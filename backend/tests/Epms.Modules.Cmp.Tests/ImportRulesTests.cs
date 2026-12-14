using Epms.Modules.Cmp.Domain;

namespace Epms.Modules.Cmp.Tests;

public class ImportRulesTests
{
    private static ParsedControl Row(int n, string? code, string? domain = "Governance", string? en = "Title", string? ar = "عنوان") =>
        new(n, code, domain, null, en, ar, null, null);

    [Fact]
    public void Suggests_columns_from_english_and_arabic_headers()
    {
        var map = ImportFields.Suggest(["Control ID", "Domain", "Title (EN)", "Title (AR)", "Requirement text", "نص المتطلب"]);
        Assert.Equal("Control ID", map[ImportFields.Code]);
        Assert.Equal("Domain", map[ImportFields.Domain]);
        Assert.Equal("Title (EN)", map[ImportFields.TitleEn]);
        Assert.Equal("Title (AR)", map[ImportFields.TitleAr]);
        Assert.Equal("Requirement text", map[ImportFields.TextEn]);
        Assert.Equal("نص المتطلب", map[ImportFields.TextAr]);

        var ar = ImportFields.Suggest(["الرمز", "المجال", "العنوان"]);
        Assert.Equal("الرمز", ar[ImportFields.Code]);
        Assert.Equal("المجال", ar[ImportFields.Domain]);
        Assert.Equal("العنوان", ar[ImportFields.TitleAr]);
    }

    [Fact]
    public void A_header_is_suggested_for_one_field_only()
    {
        var map = ImportFields.Suggest(["Title"]);
        Assert.Equal("Title", map[ImportFields.TitleEn]);
        Assert.Null(map[ImportFields.TitleAr]);
    }

    [Fact]
    public void Split_and_apply_map_cells_to_fields_with_file_row_numbers()
    {
        var file = ImportRules.Split([["Code", "", "Title"], ["CCS-1", "Gov", " Policy "], ["CCS-2", null, ""]]);
        Assert.Equal(["Code", "Column 2", "Title"], file.Headers);
        var rows = ImportRules.Apply(file, new Dictionary<string, string?> { [ImportFields.Code] = "Code", [ImportFields.Domain] = "Column 2", [ImportFields.TitleEn] = "Title" });
        Assert.Equal(new ParsedControl(2, "CCS-1", "Gov", null, "Policy", null, null, null), rows[0]);
        Assert.Equal(new ParsedControl(3, "CCS-2", null, null, null, null, null, null), rows[1]);
    }

    [Fact]
    public void Validation_counts_valid_updates_missing_arabic_and_blocking_errors()
    {
        var report = ImportRules.Validate([
            Row(2, "CCS-1-1"),
            Row(3, "CCS-1-2", ar: null),
            Row(4, "CCS-1-3"),                 // exists → will update
            Row(5, null),                      // missing code
            Row(6, "CCS-1-1"),                 // duplicate in file
            Row(7, "CCS-2-1", domain: null),   // missing domain
            Row(8, "CCS-2-2", en: null, ar: null), // missing title
            Row(9, "bad code!"),
        ], new HashSet<string> { "CCS-1-3" });

        Assert.Equal(8, report.Total);
        Assert.Equal(1, report.Valid);
        Assert.Equal(1, report.Duplicates);
        Assert.Equal(1, report.MissingArabic);
        Assert.Equal(5, report.Errors);
        Assert.False(report.CanSave);
        Assert.Contains(report.Issues, i => i is { RowNo: 5, Code: "missing_code", Blocking: true });
        Assert.Contains(report.Issues, i => i is { RowNo: 6, Code: "duplicate_in_file", Blocking: true });
        Assert.Contains(report.Issues, i => i is { RowNo: 7, Code: "missing_domain" });
        Assert.Contains(report.Issues, i => i is { RowNo: 8, Code: "missing_title" });
        Assert.Contains(report.Issues, i => i is { RowNo: 9, Code: "invalid_code" });
        Assert.Contains(report.Issues, i => i is { RowNo: 3, Code: "missing_arabic", Blocking: false });
        Assert.Equal(["ok", "no_arabic", "update", "error", "error", "error", "error", "error"], report.Preview.Select(p => p.Status));
    }

    [Fact]
    public void Clean_file_can_be_saved_and_counts_domains_case_insensitively()
    {
        var report = ImportRules.Validate([Row(2, "A-1", "Cloud"), Row(3, "A-2", "cloud"), Row(4, "A-3", "Access")], new HashSet<string>());
        Assert.True(report.CanSave);
        Assert.Equal(2, report.Domains);
        Assert.False(ImportRules.Validate([], new HashSet<string>()).CanSave);
    }

    [Fact]
    public void Overlong_title_or_text_blocks()
    {
        var report = ImportRules.Validate([new ParsedControl(2, "A-1", "D", null, new string('x', ImportRules.MaxTitle + 1), null, null, null),
            new ParsedControl(3, "A-2", "D", null, "T", null, new string('x', ImportRules.MaxText + 1), null)], new HashSet<string>());
        Assert.Equal(2, report.Errors);
        Assert.All(report.Issues.Where(i => i.Blocking), i => Assert.Equal("too_long", i.Code));
    }

    [Theory]
    [InlineData("CSC-2-2", true)]
    [InlineData("A.1.2", true)]
    [InlineData("AC-2(1)", true)]
    [InlineData("ض-١", true)]
    [InlineData("-x", false)]
    [InlineData("", false)]
    [InlineData("a b ", false)]
    public void Code_format(string code, bool ok) => Assert.Equal(ok, ImportRules.ValidCode(code));

    [Fact]
    public void Domain_code_is_a_stable_slug() => Assert.Equal("third-party-risk", ImportRules.DomainCode("  Third   Party Risk "));
}
