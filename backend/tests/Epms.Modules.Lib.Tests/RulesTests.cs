using System.Text.Json.Nodes;
using Epms.Kernel.Imports;
using Epms.Modules.Lib.Application;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Lib.Domain;

namespace Epms.Modules.Lib.Tests;

public sealed class VisibilityRuleTests
{
    [Fact]
    public void The_table_has_at_least_thirty_cases() => Assert.True(VisibilityTable.Cases().Count() >= 30);

    [Theory]
    [MemberData(nameof(VisibilityTable.Data), MemberType = typeof(VisibilityTable))]
    public void Visibility_matches_the_table(string viewer, string document, bool visible) =>
        Assert.Equal(visible, RuleCompiler.Evaluate(VisibilityRule.For(VisibilityTable.Viewers[viewer]), VisibilityTable.Documents[document]));

    [Fact]
    public void A_viewer_without_scopes_compiles_to_false_everywhere()
    {
        var rule = VisibilityRule.For(VisibilityTable.Viewers["none"]);
        Assert.True(DocRule.IsFalse(rule));
        Assert.Equal("FALSE", RuleCompiler.ToSql(rule, []));
        Assert.True(RuleCompiler.ToSearch(rule).ContainsKey("match_none"));
    }

    [Fact]
    public void Sql_uses_named_array_parameters_and_overlap_for_multi_valued_fields()
    {
        var p = new List<(string Name, string[] Values)>();
        var sql = RuleCompiler.ToSql(VisibilityRule.For(VisibilityTable.Viewers["fin_approver"]), p);
        Assert.Contains("d.acl && @vr", sql);
        Assert.Contains("d.status = ANY(@vr", sql);
        Assert.DoesNotContain(VisibilityTable.Group.ToString(), sql); // values are parameters, never inlined
        Assert.Contains(p, x => x.Values.Contains($"group:{VisibilityTable.Group}"));
    }

    [Fact]
    public void Search_filter_uses_terms_on_index_fields()
    {
        var json = RuleCompiler.ToSearch(VisibilityRule.For(VisibilityTable.Viewers["external"])).ToJsonString();
        Assert.Contains("\"acl\"", json);
        Assert.Contains("\"status\"", json);
        Assert.Contains($"user:{VisibilityTable.External}", json);
    }

    [Fact]
    public void Restricted_never_follows_from_a_role_only_from_assignment()
    {
        var restricted = VisibilityTable.Documents["pub_restricted_group"];
        foreach (var name in new[] { "employee", "author", "approver", "admin", "auditor" })
            Assert.False(RuleCompiler.Evaluate(VisibilityRule.For(VisibilityTable.Viewers[name]), restricted), name);
    }
}

public sealed class StatusTransitionTests
{
    [Theory]
    [InlineData("draft", "in_review", true)]
    [InlineData("in_review", "approved", true)]
    [InlineData("in_review", "draft", true)]
    [InlineData("approved", "published", true)]
    [InlineData("approved", "draft", true)]
    [InlineData("published", "under_revision", true)]
    [InlineData("under_revision", "published", true)]
    [InlineData("published", "retired", true)]
    [InlineData("retired", "archived", true)]
    [InlineData("draft", "published", false)]
    [InlineData("draft", "approved", false)]
    [InlineData("published", "draft", false)]
    [InlineData("retired", "published", false)]
    [InlineData("archived", "retired", false)]
    [InlineData("archived", "draft", false)]
    [InlineData("in_review", "published", false)]
    public void Transition_table(string from, string to, bool allowed) => Assert.Equal(allowed, StatusTransitions.IsAllowed(from, to));

    [Fact]
    public void Every_transition_uses_known_statuses() =>
        Assert.All(StatusTransitions.All, t => { Assert.Contains(t.From, DocumentStatuses.All); Assert.Contains(t.To, DocumentStatuses.All); });

    [Theory]
    [InlineData("draft", false, true)]
    [InlineData("draft", true, false)]
    [InlineData("in_review", false, false)]
    [InlineData("approved", true, false)]
    [InlineData("published", true, false)]
    [InlineData("retired", true, false)]
    public void Only_never_approved_drafts_can_be_deleted(string status, bool everApproved, bool can) =>
        Assert.Equal(can, DeleteRule.CanDelete(status, everApproved));

    [Theory]
    [InlineData("published", "2026-12-01", true)]
    [InlineData("under_revision", "2026-12-01", true)]
    [InlineData("published", "2026-12-06", false)]
    [InlineData("draft", "2026-01-01", false)]
    [InlineData("retired", "2026-01-01", false)]
    public void Overdue_is_review_date_passed_on_live_documents(string status, string next, bool overdue) =>
        Assert.Equal(overdue, Overdue.Is(status, DateOnly.Parse(next, System.Globalization.CultureInfo.InvariantCulture), new DateOnly(2026, 12, 6)));
}

public sealed class RelationRuleTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid();

    [Fact]
    public void Self_relation_is_rejected() => Assert.Equal("self_relation", RelationRules.Check(A, A, "references", []));

    [Fact]
    public void Unknown_kind_is_rejected() => Assert.Equal("invalid_kind", RelationRules.Check(A, B, "blocks", []));

    [Fact]
    public void Duplicate_is_rejected() => Assert.Equal("duplicate_relation", RelationRules.Check(A, B, "supports", [(A, B, "supports")]));

    [Fact]
    public void A_different_kind_between_the_same_documents_is_fine() => Assert.Null(RelationRules.Check(A, B, "references", [(A, B, "supports")]));

    [Fact]
    public void Supersedes_cycles_are_rejected_directly_and_transitively()
    {
        Assert.Equal("supersedes_cycle", RelationRules.Check(B, A, "supersedes", [(A, B, "supersedes")]));
        Assert.Equal("supersedes_cycle", RelationRules.Check(C, A, "supersedes", [(A, B, "supersedes"), (B, C, "supersedes")]));
        Assert.Null(RelationRules.Check(C, A, "references", [(A, B, "supersedes"), (B, C, "supersedes")]));
    }

    [Theory]
    [InlineData("supports", "supported_by")]
    [InlineData("supersedes", "superseded_by")]
    [InlineData("references", "referenced_by")]
    [InlineData("implements", "implemented_by")]
    public void Inverse_labels(string kind, string inverse) => Assert.Equal(inverse, RelationRules.Inverse(kind));

    [Theory]
    [InlineData("POL", true)]
    [InlineData("STD", true)]
    [InlineData("GDL", false)]
    public void Parent_type_must_be_allowed(string parent, bool ok) => Assert.Equal(ok, RelationRules.ParentAllowed(parent, ["POL", "STD"]));
}

public sealed class ArabicNormalizerTests
{
    [Theory]
    [InlineData("أمن", "امن")]
    [InlineData("إدارة", "اداره")]
    [InlineData("آلية", "اليه")]
    [InlineData("ٱلسياسة", "السياسه")]
    [InlineData("مستوى", "مستوي")]
    [InlineData("سياسة", "سياسه")]
    [InlineData("سياسـة", "سياسه")]
    [InlineData("السِّيَاسَةُ", "السياسه")]
    [InlineData("Policy 2026", "Policy 2026")]
    [InlineData("", "")]
    public void Normalizes_the_character_map(string input, string expected) => Assert.Equal(expected, ArabicNormalizer.Normalize(input));

    [Fact]
    public void Variants_meet() => Assert.Equal(ArabicNormalizer.Normalize("أمن المعلومات"), ArabicNormalizer.Normalize("امن المعلومات"));
}

public sealed class ImportIssueTests
{
    private static ImportRow Row(params (string K, string? V)[] values) => new(2, values.ToDictionary(v => v.K, v => v.V));

    private static ImportRow Valid(params (string K, string? V)[] overrides)
    {
        var d = new Dictionary<string, string?>
        {
            ["title_en"] = "Travel Policy", ["title_ar"] = "سياسة السفر", ["type"] = "POL", ["category"] = "fin", ["department"] = "FIN",
            ["owner_email"] = "sara.alqahtani@nour.example", ["classification"] = "internal", ["effective_date"] = "2025-01-01", ["review_months"] = "12",
        };
        foreach (var (k, v) in overrides) d[k] = v;
        return new ImportRow(2, d);
    }

    private static List<RowError> Validate(ImportRow r) =>
        new DocumentImporter(null!, null!, null!, null!, null!, null!, null!, null!, new ImportContext(), null!, null!, null!, []).Validate(r).ToList();

    [Fact]
    public void A_complete_row_has_no_issues() => Assert.Empty(Validate(Valid()));

    [Fact]
    public void Missing_both_titles_is_an_error() =>
        Assert.Contains(Validate(Valid(("title_en", null), ("title_ar", null))), e => e is { Code: "title_missing", Warning: false });

    [Fact]
    public void Missing_arabic_title_is_a_warning() =>
        Assert.Contains(Validate(Valid(("title_ar", null))), e => e is { Code: "arabic_title_missing", Warning: true });

    [Fact]
    public void Missing_effective_date_is_an_error() =>
        Assert.Contains(Validate(Valid(("effective_date", null))), e => e is { Code: "missing_effective_date", Warning: false });

    [Theory]
    [InlineData("secret", "invalid_classification")]
    [InlineData("restricted", "restricted_not_importable")]
    public void Classification_issues(string value, string code) => Assert.Contains(Validate(Valid(("classification", value))), e => e.Code == code);

    [Theory]
    [InlineData("0")]
    [InlineData("121")]
    [InlineData("twelve")]
    public void Review_months_out_of_range(string value) => Assert.Contains(Validate(Valid(("review_months", value))), e => e.Code == "invalid_review_months");

    [Theory]
    [InlineData("owner_not_found", false)]
    [InlineData("unknown_type", false)]
    [InlineData("unknown_department", false)]
    [InlineData("file_not_in_zip", false)]
    [InlineData("file_rejected", false)]
    [InlineData("missing_required_field", false)]
    [InlineData("invalid_custom_field", false)]
    [InlineData("unknown_category_mapped", true)]
    [InlineData("arabic_title_missing", true)]
    public void Every_issue_code_has_bilingual_text_and_a_level(string code, bool warning)
    {
        var e = DocumentImporter.Issue(code, arg: "X");
        Assert.Equal(code, e.Code);
        Assert.Equal(warning, e.Warning);
        Assert.NotEqual(code, e.MessageEn);
        Assert.Matches("[؀-ۿ]", e.MessageAr);
    }

    [Fact]
    public void Natural_key_ignores_case_and_spaces() =>
        Assert.Equal(new DocumentImporter(null!, null!, null!, null!, null!, null!, null!, null!, new ImportContext(), null!, null!, null!, []).NaturalKey(Valid()),
            new DocumentImporter(null!, null!, null!, null!, null!, null!, null!, null!, new ImportContext(), null!, null!, null!, [])
                .NaturalKey(Valid(("title_en", "  travel POLICY "), ("type", "pol"), ("department", "fin"))));

    [Fact]
    public void Custom_fields_parse_from_key_value_pairs()
    {
        var o = DocumentImporter.ParseCustom("regulatory_reference=SAMA 3.1; approver_committee = Board؛ broken");
        Assert.Equal("SAMA 3.1", o["regulatory_reference"]!.GetValue<string>());
        Assert.Equal("Board", o["approver_committee"]!.GetValue<string>());
        Assert.Equal(2, o.Count);
    }

    [Theory]
    [InlineData("notes.txt", "hello", "hello")]
    [InlineData("policy.docx", "binary", "")]
    public void Plain_text_sources_are_indexed(string name, string content, string expected) =>
        Assert.Equal(expected, DocumentImporter.ExtractText(name, System.Text.Encoding.UTF8.GetBytes(content)));

    private sealed class StubExtractor : Epms.Modules.Lib.Contracts.IAttachmentTextExtractor
    {
        public string Extract(string name, byte[] content) => $"extracted from {name}";
    }

    /// <summary>G-M03-1: Word and PDF files of a bulk import are text-indexed through the M04 extractor; other binaries stay unindexed.</summary>
    [Theory]
    [InlineData("policy.docx", "extracted from policy.docx")]
    [InlineData("scan.PDF", "extracted from scan.PDF")]
    [InlineData("notes.md", "plain")]
    [InlineData("diagram.png", "")]
    public void Word_and_pdf_sources_go_through_the_extractor(string name, string expected) =>
        Assert.Equal(expected, DocumentImporter.ExtractText(name, System.Text.Encoding.UTF8.GetBytes("plain"), new StubExtractor()));
}

public sealed class SearchParsingTests
{
    private static readonly Dictionary<string, CategoryRef> Cats = [];

    [Fact]
    public void A_clause_hit_carries_the_clause_number_and_highlighted_text()
    {
        var hit = JsonNode.Parse("""
        { "_score": 4.0, "_source": { "id": "01a2477f-6295-730e-833e-00959c6399a4", "code": "POL-IT-0012", "type": "POL", "title_en": "Acceptable Use Policy",
          "status": "published", "department": "IT", "summary_en": "Defines <rules>" },
          "highlight": { "title_en": ["Acceptable <mark>Use</mark> Policy"] },
          "inner_hits": { "clauses": { "hits": { "hits": [ { "_source": { "number": "3.2", "stable_key": "c3-2" },
            "highlight": { "clauses.text_en": ["must use <mark>multi-factor</mark> authentication"] } } ] } } } }
        """)!;
        var h = SearchService.Hit(hit, Cats, 8.0);
        Assert.Equal(new ClauseHit("3.2", "c3-2"), h.Clause);
        Assert.Contains("<mark>multi-factor</mark>", h.SnippetHtml);
        Assert.Equal("Acceptable <mark>Use</mark> Policy", h.TitleHtml);
        Assert.Equal(0.5, h.Relevance);
    }

    [Fact]
    public void Without_a_clause_hit_the_summary_is_html_encoded()
    {
        var hit = JsonNode.Parse("""
        { "_score": 1.0, "_source": { "id": "01a2477f-6295-730e-833e-00959c6399a4", "code": "POL-IT-0012", "type": "POL",
          "status": "published", "department": "IT", "summary_en": "Defines <script>" } }
        """)!;
        var h = SearchService.Hit(hit, Cats, 1.0);
        Assert.Null(h.Clause);
        Assert.Equal("Defines &lt;script&gt;", h.SnippetHtml);
        Assert.Equal(1.0, h.Relevance);
    }

    [Theory]
    [InlineData("POL-IT", true)]
    [InlineData("pol-", true)]
    [InlineData("POL-IT-0012", true)]
    [InlineData("policy", false)]
    [InlineData("سياسة", false)]
    public void Id_like_queries_only_match_codes(string q, bool codeLike) => Assert.Equal(codeLike, SearchService.CodeLike(q));

    [Fact]
    public void The_text_query_covers_titles_summaries_clauses_and_attachments()
    {
        var json = SearchService.TextQuery("password").ToJsonString();
        foreach (var f in new[] { "title_en^3", "title_ar^3", "summary_en^1.5", "clauses.text_ar", "attachments.text.ar", "code.prefix" })
            Assert.Contains(f, json);
    }
}
