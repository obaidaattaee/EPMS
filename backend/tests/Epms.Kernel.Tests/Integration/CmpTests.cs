using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Epms.Modules.Cmp.Application;
using Epms.Modules.Pub.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M15 integration on the Nour seed: the permission matrix (manage all / own documents / view / none), framework, domain and control CRUD with
/// audit, mapping rules (own documents only, duplicates, clause keys), coverage roll-up and equivalence borrowing, the import wizard (CSV with
/// blocking errors, a clean CSV, an OSCAL new version with its change log), AI suggestions, the evidence pack, event redelivery and tenant isolation.
/// Every write goes to frameworks created here, so the seeded numbers other tests and the demo rely on stay as they are.
/// </summary>
[Collection("epms")]
public sealed class CmpTests(EpmsFixture f)
{
    private const string Sara = "u01", Noura = "u03", Omar = "u06", Lina = "u07";

    private HttpClient C(string user) => f.Client(user: user);

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private static async Task<string> Error(HttpResponseMessage r, HttpStatusCode status)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("code").GetString()!;
    }

    private Task<long> Count(string sql) => f.ScalarAsync(sql, f.Nour.Id, f.AppConnectionString);

    private static string Unique(string prefix) => $"{prefix}{Guid.NewGuid().ToString("N")[..5].ToUpperInvariant()}";

    private async Task<JsonElement> NewFrameworkAsync(string? shortCode = null, string version = "1.0") =>
        await Json(await C(Omar).PostAsJsonAsync("/api/v1/frameworks", new
        {
            @short = shortCode ?? Unique("T"), nameEn = "Test framework", nameAr = "إطار اختبار", authorityEn = "Test authority", authorityAr = "جهة اختبار",
            version, kind = "regulatory", color = "#00869B",
        }));

    private async Task<Guid> DomainAsync(Guid fw, string code, string name) =>
        (await Json(await C(Omar).PostAsJsonAsync($"/api/v1/frameworks/{fw}/domains", new { code, nameEn = name, nameAr = name + " ع" }))).GetProperty("id").GetGuid();

    private async Task<JsonElement> ControlAsync(Guid fw, Guid domain, string code, string? titleAr = "ضابط") =>
        await Json(await C(Omar).PostAsJsonAsync($"/api/v1/frameworks/{fw}/controls", new { code, domainId = domain, titleEn = $"Control {code}", titleAr, textEn = "Requirement" }));

    private async Task<Guid> DocumentIdAsync(string code) =>
        (await Json(await C(Omar).GetAsync($"/api/v1/lib/documents?q={code}&limit=5"))).GetProperty("items").EnumerateArray()
            .First(d => d.GetProperty("code").GetString() == code).GetProperty("id").GetGuid();

    private async Task<JsonElement> ControlRowAsync(Guid fw, string code) =>
        (await Json(await C(Omar).GetAsync($"/api/v1/frameworks/{fw}/controls"))).GetProperty("items").EnumerateArray()
            .First(c => c.GetProperty("code").GetString() == code);

    private static Guid Id(JsonElement e) => e.GetProperty("id").GetGuid();

    // ── permissions ──

    [Fact]
    public async Task Permission_matrix_manage_view_own_and_none()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await C(Sara).GetAsync("/api/v1/frameworks")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await C(Sara).GetAsync("/api/v1/coverage/heatmap")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await C(Noura).GetAsync("/api/v1/coverage/heatmap")).StatusCode);

        var asAuditor = await Json(await C(Lina).GetAsync("/api/v1/frameworks"));
        Assert.False(asAuditor.GetProperty("canManage").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await C(Lina).GetAsync("/api/v1/coverage/heatmap")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await C(Lina).PostAsJsonAsync("/api/v1/frameworks",
            new { @short = Unique("X"), nameEn = "x", authorityEn = "x", version = "1", kind = "regulatory" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await C(Lina).PostAsJsonAsync("/api/v1/coverage/equivalences", new { controlA = Guid.NewGuid(), controlB = Guid.NewGuid() })).StatusCode);

        Assert.True((await Json(await C(Omar).GetAsync("/api/v1/frameworks"))).GetProperty("canManage").GetBoolean());
    }

    [Fact]
    public async Task Seeded_frameworks_match_the_mockup()
    {
        var items = (await Json(await C(Lina).GetAsync("/api/v1/frameworks"))).GetProperty("items").EnumerateArray().ToList();
        var qms = items.First(i => i.GetProperty("short").GetString() == "QMS");
        Assert.False(qms.GetProperty("active").GetBoolean());
        Assert.Equal(20, qms.GetProperty("controls").GetInt32());
        var cscf = items.First(i => i.GetProperty("short").GetString() == "CSCF");
        Assert.Equal("2.0", cscf.GetProperty("version").GetString());
        Assert.Equal(54, cscf.GetProperty("controls").GetInt32());
        Assert.DoesNotContain(items, i => i.GetProperty("short").GetString() == "CSCF" && i.GetProperty("version").GetString() == "1.0"); // superseded

        var control = await Json(await C(Lina).GetAsync("/api/v1/controls/CSC-2-2"));
        Assert.Contains(control.GetProperty("documents").EnumerateArray(), d => d.GetProperty("code").GetString() == "POL-IT-0012");
    }

    // ── frameworks, domains, controls ──

    [Fact]
    public async Task Framework_domain_and_control_crud_is_validated_and_audited()
    {
        var fw = await NewFrameworkAsync();
        var id = Id(fw);
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'framework.created' AND object_id = '{id}'"));
        var shortCode = fw.GetProperty("short").GetString();
        Assert.Equal("framework_exists", await Error(await C(Omar).PostAsJsonAsync("/api/v1/frameworks",
            new { @short = shortCode, nameEn = "dup", authorityEn = "x", version = "1.0", kind = "regulatory" }), HttpStatusCode.Conflict));

        // Without a short code the server derives one from the name and never collides.
        var derived1 = await Json(await C(Omar).PostAsJsonAsync("/api/v1/frameworks", new { nameEn = "Derived Short Name", authorityEn = "x", version = "1.0", kind = "internal" }));
        var derived2 = await Json(await C(Omar).PostAsJsonAsync("/api/v1/frameworks", new { nameEn = "Derived Short Name", authorityEn = "x", version = "1.0", kind = "internal" }));
        Assert.NotEqual(derived1.GetProperty("short").GetString(), derived2.GetProperty("short").GetString());

        var gov = await DomainAsync(id, "gov", "Governance");
        Assert.Equal("domain_exists", await Error(await C(Omar).PostAsJsonAsync($"/api/v1/frameworks/{id}/domains", new { code = "gov", nameEn = "Again" }), HttpStatusCode.Conflict));

        await ControlAsync(id, gov, "CCS-1-1", titleAr: null); // English only is allowed
        Assert.Equal("control_code_exists", await Error(await C(Omar).PostAsJsonAsync($"/api/v1/frameworks/{id}/controls",
            new { code = "ccs-1-1", domainId = gov, titleEn = "Same code" }), HttpStatusCode.Conflict));
        var row = await ControlRowAsync(id, "CCS-1-1");
        Assert.Equal(JsonValueKind.Null, row.GetProperty("titleAr").ValueKind);
        Assert.Equal("none", row.GetProperty("coverage").GetString());

        var patched = await C(Omar).PatchAsJsonAsync($"/api/v1/frameworks/{id}/controls/{Id(row)}", new { code = "CCS-1-1", domainId = gov, titleEn = "Renamed", titleAr = "معدّل" });
        await Json(patched);
        Assert.Equal("معدّل", (await ControlRowAsync(id, "CCS-1-1")).GetProperty("titleAr").GetString());

        await Json(await C(Omar).PostAsync($"/api/v1/frameworks/{id}/deactivate", null));
        Assert.False((await Json(await C(Omar).GetAsync($"/api/v1/frameworks/{id}"))).GetProperty("framework").GetProperty("active").GetBoolean());
        await Json(await C(Omar).PostAsync($"/api/v1/frameworks/{id}/activate", null));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'framework.deactivated' AND object_id = '{id}'"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'framework.activated' AND object_id = '{id}'"));

        // An unmapped control is deleted outright.
        var del = await Json(await C(Omar).DeleteAsync($"/api/v1/frameworks/{id}/controls/{Id(row)}"));
        Assert.Equal("deleted", del.GetProperty("outcome").GetString());
    }

    // ── mappings and coverage ──

    [Fact]
    public async Task Owners_map_only_their_own_documents_and_coverage_follows()
    {
        var fw = Id(await NewFrameworkAsync());
        var dom = await DomainAsync(fw, "ops", "Operations");
        var ctl = Id(await ControlAsync(fw, dom, "OPS-1"));
        var own = await DocumentIdAsync("POL-IS-0001");      // Noura's, published
        var notMine = await DocumentIdAsync("POL-PR-0002");  // Dana's

        Assert.Equal(HttpStatusCode.Forbidden, (await C(Sara).PostAsJsonAsync("/api/v1/mappings", new { controlId = ctl, documentId = own, coverage = "full" })).StatusCode);
        Assert.Equal("not_document_owner", await Error(await C(Noura).PostAsJsonAsync("/api/v1/mappings",
            new { controlId = ctl, documentId = notMine, coverage = "full" }), HttpStatusCode.Forbidden));
        Assert.Equal(HttpStatusCode.Forbidden, (await C(Lina).PostAsJsonAsync("/api/v1/mappings", new { controlId = ctl, documentId = own, coverage = "full" })).StatusCode);
        Assert.Equal("clause_not_found", await Error(await C(Noura).PostAsJsonAsync("/api/v1/mappings",
            new { controlId = ctl, documentId = own, clauseKey = "no-such-clause", coverage = "full" }), HttpStatusCode.UnprocessableEntity));

        var m = await Json(await C(Noura).PostAsJsonAsync("/api/v1/mappings", new { controlId = ctl, documentId = own, coverage = "partial" }));
        Assert.Equal("mapping_exists", await Error(await C(Noura).PostAsJsonAsync("/api/v1/mappings",
            new { controlId = ctl, documentId = own, coverage = "full" }), HttpStatusCode.Conflict));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'mapping.added' AND object_id = '{Id(m)}'"));

        var row = await ControlRowAsync(fw, "OPS-1");
        Assert.Equal("partial", row.GetProperty("coverage").GetString());
        Assert.Contains("POL-IS-0001", row.GetProperty("documents").EnumerateArray().Select(d => d.GetString()));
        var info = (await Json(await C(Omar).GetAsync($"/api/v1/frameworks/{fw}"))).GetProperty("framework");
        Assert.Equal(100, info.GetProperty("pct").GetInt32());

        await Json(await C(Noura).PatchAsJsonAsync($"/api/v1/mappings/{Id(m)}", new { coverage = "full" }));
        Assert.Equal("full", (await ControlRowAsync(fw, "OPS-1")).GetProperty("coverage").GetString());

        // Mapped controls are retired, not deleted; the mapping stays for the evidence trail.
        Assert.Equal(HttpStatusCode.NoContent, (await C(Noura).DeleteAsync($"/api/v1/mappings/{Id(m)}")).StatusCode);
        Assert.Equal("none", (await ControlRowAsync(fw, "OPS-1")).GetProperty("coverage").GetString());
        Assert.Equal(0, (await Json(await C(Omar).GetAsync($"/api/v1/frameworks/{fw}"))).GetProperty("framework").GetProperty("pct").GetInt32());
    }

    [Fact]
    public async Task Clause_level_mapping_uses_the_current_versions_clause_keys()
    {
        var fw = Id(await NewFrameworkAsync());
        var ctl = Id(await ControlAsync(fw, await DomainAsync(fw, "c", "Clauses"), "CL-1"));
        var doc = await DocumentIdAsync("POL-IS-0001");
        var clause = (await Json(await C(Noura).GetAsync($"/api/v1/mappings/clauses?document={doc}"))).GetProperty("items")[0];
        var m = await Json(await C(Noura).PostAsJsonAsync("/api/v1/mappings",
            new { controlId = ctl, documentId = doc, clauseKey = clause.GetProperty("key").GetString(), coverage = "full" }));
        Assert.Equal(clause.GetProperty("number").GetString(), m.GetProperty("clauseNumber").GetString());
        var forDoc = await Json(await C(Noura).GetAsync($"/api/v1/mappings?document={doc}"));
        Assert.Contains(forDoc.GetProperty("items").EnumerateArray(), i => i.GetProperty("mapping").GetProperty("controlCode").GetString() == "CL-1");
    }

    [Fact]
    public async Task A_clause_new_in_the_version_under_review_can_be_mapped()
    {
        // POL-IT-0012: v3.1 is published, v4.0 is in review with a new §3.5 on generative AI tools (key c3-5). The editor shows v4.0.
        var fw = Id(await NewFrameworkAsync());
        var ctl = Id(await ControlAsync(fw, await DomainAsync(fw, "ai", "AI"), "AI-1"));
        var doc = await DocumentIdAsync("POL-IT-0012");
        var offered = (await Json(await C(Noura).GetAsync($"/api/v1/mappings/clauses?document={doc}"))).GetProperty("items").EnumerateArray()
            .Select(c => c.GetProperty("key").GetString()).ToList();
        Assert.Contains("c3-5", offered);
        var m = await Json(await C(Noura).PostAsJsonAsync("/api/v1/mappings", new { controlId = ctl, documentId = doc, clauseKey = "c3-5", coverage = "partial" }));
        Assert.Equal("3.5", m.GetProperty("clauseNumber").GetString());
    }

    [Fact]
    public async Task A_manual_mapping_settles_the_identical_ai_suggestion()
    {
        // Seeded suggestion: POL-IT-0012 §3.6 → CSC-3-1, 88% (the clause key is looked up by its number in the version the editor shows).
        var open = (await Json(await C(Omar).GetAsync("/api/v1/mapping-suggestions?status=new"))).GetProperty("items").EnumerateArray()
            .First(x => x.GetProperty("controlCode").GetString() == "CSC-3-1" && x.GetProperty("documentCode").GetString() == "POL-IT-0012");
        var doc = open.GetProperty("documentId").GetGuid();
        var key = (await Json(await C(Noura).GetAsync($"/api/v1/mappings/clauses?document={doc}"))).GetProperty("items").EnumerateArray()
            .First(c => c.GetProperty("number").GetString() == open.GetProperty("clauseNumber").GetString()).GetProperty("key").GetString();
        await Json(await C(Noura).PostAsJsonAsync("/api/v1/mappings", new { controlId = open.GetProperty("controlId").GetGuid(), documentId = doc, clauseKey = key, coverage = "full" }));
        var after = (await Json(await C(Omar).GetAsync("/api/v1/mapping-suggestions?status=new"))).GetProperty("items").EnumerateArray();
        Assert.DoesNotContain(after, x => x.GetProperty("id").GetGuid() == Id(open));
    }

    [Fact]
    public async Task Equivalence_lends_coverage_across_frameworks_one_hop()
    {
        var a = Id(await NewFrameworkAsync());
        var b = Id(await NewFrameworkAsync());
        var ca = Id(await ControlAsync(a, await DomainAsync(a, "x", "X"), "EQA-1"));
        var db = await DomainAsync(b, "y", "Y");
        var cb = Id(await ControlAsync(b, db, "EQB-1"));
        var cb2 = Id(await ControlAsync(b, db, "EQB-2"));

        Assert.Equal("equivalence_same_framework", await Error(await C(Omar).PostAsJsonAsync("/api/v1/coverage/equivalences",
            new { controlA = cb, controlB = cb2 }), HttpStatusCode.BadRequest));
        Assert.Equal("equivalence_self", await Error(await C(Omar).PostAsJsonAsync("/api/v1/coverage/equivalences",
            new { controlA = ca, controlB = ca }), HttpStatusCode.BadRequest));
        var eq = await Json(await C(Omar).PostAsJsonAsync("/api/v1/coverage/equivalences", new { controlA = ca, controlB = cb, basisEn = "Same requirement" }));
        Assert.Equal("equivalence_exists", await Error(await C(Omar).PostAsJsonAsync("/api/v1/coverage/equivalences",
            new { controlA = cb, controlB = ca }), HttpStatusCode.Conflict));

        await Json(await C(Omar).PostAsJsonAsync("/api/v1/mappings", new { controlId = ca, documentId = await DocumentIdAsync("POL-IS-0001"), coverage = "full" }));
        var borrowed = await ControlRowAsync(b, "EQB-1");
        Assert.Equal("full", borrowed.GetProperty("coverage").GetString());
        Assert.True(borrowed.GetProperty("viaEquivalence").GetBoolean());
        Assert.Equal("none", (await ControlRowAsync(b, "EQB-2")).GetProperty("coverage").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await C(Omar).DeleteAsync($"/api/v1/coverage/equivalences/{Id(eq)}")).StatusCode);
        Assert.Equal("none", (await ControlRowAsync(b, "EQB-1")).GetProperty("coverage").GetString());
    }

    // ── import ──

    private async Task<JsonElement> StartImportAsync(string name, byte[] content, string format, string mode = "new", Guid? target = null)
    {
        var type = format == "csv" ? "text/csv" : "application/json";
        var file = await FilePipelineTests.UploadAsync(f, C(Omar), name, content, type, "cmp");
        return await Json(await C(Omar).PostAsJsonAsync("/api/v1/frameworks/imports", new { fileId = file, format, mode, targetFrameworkId = target }));
    }

    private static string FixturePath(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "tests", "fixtures"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "tests", "fixtures", "frameworks", name);
    }

    [Fact]
    public async Task Csv_import_suggests_columns_blocks_on_errors_and_saves_a_clean_file()
    {
        var job = await StartImportAsync("cloud-controls.csv", await File.ReadAllBytesAsync(FixturePath("cloud-controls.csv")), "csv");
        var jobId = Id(job);
        var suggested = job.GetProperty("suggested");
        Assert.Equal("Control code", suggested.GetProperty("code").GetString());
        Assert.Equal("Title (AR)", suggested.GetProperty("title_ar").GetString());
        Assert.Equal("columns_not_mapped", await Error(await C(Omar).PostAsync($"/api/v1/frameworks/imports/{jobId}/validate", null), HttpStatusCode.Conflict));

        await Json(await C(Omar).PutAsJsonAsync($"/api/v1/frameworks/imports/{jobId}/columns", JsonSerializer.Deserialize<Dictionary<string, string?>>(suggested.GetRawText())));
        var report = (await Json(await C(Omar).PostAsync($"/api/v1/frameworks/imports/{jobId}/validate", null))).GetProperty("report");
        Assert.Equal(5, report.GetProperty("total").GetInt32());
        Assert.Equal(1, report.GetProperty("missingArabic").GetInt32());
        Assert.Equal(2, report.GetProperty("errors").GetInt32()); // the repeated code and the row with no code
        Assert.Equal("import_not_validated", await Error(await C(Omar).PostAsJsonAsync($"/api/v1/frameworks/imports/{jobId}/save",
            new { nameEn = "Cloud", @short = Unique("CC"), version = "1.0", authorityEn = "x", kind = "regulatory" }), HttpStatusCode.Conflict));

        var clean = "Control code,Domain,Title (EN),Title (AR)\nCC-1,Identity,SSO,الدخول الموحد\nCC-2,Identity,Reviews,\nCC-3,Data,Encryption,التشفير\n";
        var job2 = await StartImportAsync("clean.csv", Encoding.UTF8.GetBytes(clean), "csv");
        await Json(await C(Omar).PutAsJsonAsync($"/api/v1/frameworks/imports/{Id(job2)}/columns",
            JsonSerializer.Deserialize<Dictionary<string, string?>>(job2.GetProperty("suggested").GetRawText())));
        var ok = (await Json(await C(Omar).PostAsync($"/api/v1/frameworks/imports/{Id(job2)}/validate", null))).GetProperty("report");
        Assert.Equal(0, ok.GetProperty("errors").GetInt32());
        var saved = await Json(await C(Omar).PostAsJsonAsync($"/api/v1/frameworks/imports/{Id(job2)}/save",
            new { nameEn = "Cloud controls", @short = Unique("CC"), version = "1.0", authorityEn = "Cloud body", kind = "regulatory" }));
        Assert.Equal(3, saved.GetProperty("savedControls").GetInt32());
        Assert.Equal(2, saved.GetProperty("savedDomains").GetInt32());
        var fw = saved.GetProperty("resultFrameworkId").GetGuid();
        Assert.Equal(3, (await Json(await C(Omar).GetAsync($"/api/v1/frameworks/{fw}/controls"))).GetProperty("items").GetArrayLength());
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'framework.imported' AND object_id = '{fw}'"));
        Assert.Equal("import_already_saved", await Error(await C(Omar).PostAsJsonAsync($"/api/v1/frameworks/imports/{Id(job2)}/save",
            new { nameEn = "Again", @short = Unique("CC"), version = "1.0", authorityEn = "x", kind = "regulatory" }), HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Oscal_new_version_supersedes_the_old_one_with_a_change_log()
    {
        var shortCode = Unique("OS");
        var v1 = Id(await NewFrameworkAsync(shortCode, "1.0"));
        var ac = await DomainAsync(v1, "access-control", "Access Control");
        await ControlAsync(v1, ac, "AC-1");
        await ControlAsync(v1, ac, "AC-2");
        await ControlAsync(v1, ac, "AC-9"); // not in the new version → removed

        var job = await StartImportAsync("cloud-controls.oscal.json", await File.ReadAllBytesAsync(FixturePath("cloud-controls.oscal.json")), "oscal", "version", v1);
        Assert.Equal("oscal_has_fixed_columns", await Error(await C(Omar).PutAsJsonAsync($"/api/v1/frameworks/imports/{Id(job)}/columns",
            new Dictionary<string, string?> { ["code"] = "x" }), HttpStatusCode.Conflict));
        var validated = await Json(await C(Omar).PostAsync($"/api/v1/frameworks/imports/{Id(job)}/validate", null));
        var changes = validated.GetProperty("changes");
        Assert.Equal(3, changes.GetProperty("added").GetInt32());   // AC-2(1), IR-1, GEN-1
        Assert.Equal(2, changes.GetProperty("changed").GetInt32()); // titles differ
        Assert.Equal(1, changes.GetProperty("removed").GetInt32());
        var saved = await Json(await C(Omar).PostAsJsonAsync($"/api/v1/frameworks/imports/{Id(job)}/save",
            new { nameEn = "Test framework", @short = shortCode, version = "2.0", authorityEn = "Test authority", kind = "regulatory" }));
        var v2 = saved.GetProperty("resultFrameworkId").GetGuid();

        var list = (await Json(await C(Omar).GetAsync("/api/v1/frameworks"))).GetProperty("items").EnumerateArray().Select(Id).ToList();
        Assert.Contains(v2, list);
        Assert.DoesNotContain(v1, list);
        var log = await Json(await C(Omar).GetAsync($"/api/v1/frameworks/{v2}/changes"));
        Assert.Equal("1.0", log.GetProperty("fromVersion").GetString());
        Assert.Contains(log.GetProperty("items").EnumerateArray(), i => i.GetProperty("change").GetString() == "removed" && i.GetProperty("code").GetString() == "AC-9");
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Cmp.FrameworkImported' AND payload::text LIKE '%{v2}%'"));
    }

    [Fact]
    public async Task A_file_that_is_not_oscal_is_refused()
    {
        // OSCAL is parsed as soon as the job starts, so a broken catalog never becomes a job.
        var file = await FilePipelineTests.UploadAsync(f, C(Omar), "broken.oscal.json", await File.ReadAllBytesAsync(FixturePath("broken.oscal.json")), "application/json", "cmp");
        var before = await Count("SELECT count(*) FROM cmp.import_job");
        Assert.Equal("not_oscal_catalog", await Error(await C(Omar).PostAsJsonAsync("/api/v1/frameworks/imports", new { fileId = file, format = "oscal", mode = "new" }),
            HttpStatusCode.UnprocessableEntity));
        Assert.Equal(before, await Count("SELECT count(*) FROM cmp.import_job"));
    }

    // ── AI suggestions ──

    [Fact]
    public async Task Suggestions_are_decided_once_by_a_human()
    {
        var items = (await Json(await C(Omar).GetAsync("/api/v1/mapping-suggestions?status=new"))).GetProperty("items").EnumerateArray().ToList();
        var s = items.First(x => x.GetProperty("controlCode").GetString() == "PDP-3-1"); // CSC-3-1 is left to the manual-mapping test
        Assert.Equal(HttpStatusCode.Forbidden, (await C(Lina).PostAsync($"/api/v1/mapping-suggestions/{Id(s)}/accept", null)).StatusCode);
        await Json(await C(Omar).PostAsync($"/api/v1/mapping-suggestions/{Id(s)}/accept", null));
        Assert.Equal("suggestion_decided", await Error(await C(Omar).PostAsync($"/api/v1/mapping-suggestions/{Id(s)}/dismiss", null), HttpStatusCode.Conflict));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'suggestion.accepted' AND object_id = '{Id(s)}'"));
        // Accepting links the suggestion to a mapping of that control and document (a new one, or the identical one already there).
        Assert.Equal(1, await Count($"SELECT count(*) FROM cmp.mapping m JOIN cmp.mapping_suggestion x ON x.mapping_id = m.id WHERE x.id = '{Id(s)}' AND m.control_id = '{s.GetProperty("controlId").GetGuid()}' AND m.document_id = '{s.GetProperty("documentId").GetGuid()}'"));
    }

    [Fact]
    public async Task Accept_all_above_a_threshold_maps_only_documents_the_caller_may_map()
    {
        // Own framework and suggestions at 99%+ so the seeded ones (92, 88, 76, 64) and other tests are untouched.
        var fw = Id(await NewFrameworkAsync());
        var dom = await DomainAsync(fw, "B1", "Bulk");
        var c1 = Id(await ControlAsync(fw, dom, "BLK-1"));
        var c2 = Id(await ControlAsync(fw, dom, "BLK-2"));
        var c3 = Id(await ControlAsync(fw, dom, "BLK-3"));
        var mine = await DocumentIdAsync("POL-IT-0012");    // Noura owns it
        var theirs = await DocumentIdAsync("STD-IT-0011");  // owned by someone else
        async Task<Guid> Suggest(Guid doc, Guid ctl, decimal conf)
        {
            var id = Guid.CreateVersion7();
            Assert.Equal(1, await Count($"""
                WITH ins AS (INSERT INTO cmp.mapping_suggestion (id, tenant_id, document_id, control_id, confidence, model, status, created_at)
                VALUES ('{id}', '{f.Nour.Id}', '{doc}', '{ctl}', {conf.ToString(System.Globalization.CultureInfo.InvariantCulture)}, 'test', 'new', now()) RETURNING 1)
                SELECT count(*) FROM ins
                """));
            return id;
        }
        var a = await Suggest(mine, c1, 99.5m);
        var b = await Suggest(mine, c2, 99.2m);
        var other = await Suggest(theirs, c3, 99.1m);
        var low = await Suggest(mine, c3, 90m);

        var r = await Json(await C(Noura).PostAsJsonAsync("/api/v1/mapping-suggestions/accept-bulk", new { minConfidence = 99 }));
        Assert.Equal(2, r.GetProperty("accepted").GetInt32());
        Assert.Equal([other], r.GetProperty("skipped").EnumerateArray().Select(x => x.GetGuid()).ToArray());

        Assert.Equal(2, await Count($"SELECT count(*) FROM cmp.mapping WHERE ai_suggested AND document_id = '{mine}' AND control_id IN ('{c1}', '{c2}')"));
        Assert.Equal(2, await Count($"SELECT count(*) FROM cmp.mapping_suggestion x JOIN iam.\"user\" u ON u.id = x.decided_by WHERE x.id IN ('{a}', '{b}') AND x.status = 'accepted' AND u.handle = '{Noura}' AND x.mapping_id IS NOT NULL"));
        Assert.Equal(2, await Count($"SELECT count(*) FROM cmp.mapping_suggestion WHERE id IN ('{other}', '{low}') AND status = 'new'"));
        Assert.Equal(0, await Count($"SELECT count(*) FROM cmp.mapping WHERE control_id = '{c3}'"));
    }

    [Fact]
    public async Task Deactivating_keeps_mappings_and_reactivating_restores_the_same_numbers()
    {
        var fw = Id(await NewFrameworkAsync());
        var dom = await DomainAsync(fw, "D1", "Deact");
        var c1 = Id(await ControlAsync(fw, dom, "DA-1"));
        await ControlAsync(fw, dom, "DA-2");
        await Json(await C(Omar).PostAsJsonAsync("/api/v1/mappings", new { controlId = c1, documentId = await DocumentIdAsync("POL-IS-0001"), coverage = "full" }));
        async Task<JsonElement?> Row() => (await Json(await C(Omar).GetAsync("/api/v1/coverage/heatmap"))).GetProperty("items").EnumerateArray()
            .Cast<JsonElement?>().FirstOrDefault(r => r!.Value.GetProperty("frameworkId").GetGuid() == fw);
        var before = (await Row())!.Value.GetRawText();
        Assert.Equal(50, (await Row())!.Value.GetProperty("pct").GetInt32());

        await Json(await C(Omar).PostAsync($"/api/v1/frameworks/{fw}/deactivate", null));
        Assert.Null(await Row()); // inactive frameworks are left out of the heatmap
        Assert.Equal(1, await Count($"SELECT count(*) FROM cmp.mapping WHERE control_id = '{c1}'"));

        await Json(await C(Omar).PostAsync($"/api/v1/frameworks/{fw}/activate", null));
        Assert.Equal(before, (await Row())!.Value.GetRawText());
    }

    [Fact]
    public async Task With_ai_mapping_off_the_suggestion_endpoints_are_refused()
    {
        async Task Flag(bool on)
        {
            await using var conn = new Npgsql.NpgsqlConnection(f.SuperConnectionString);
            await conn.OpenAsync();
            await using var cmd = new Npgsql.NpgsqlCommand($"UPDATE kernel.feature_flag SET enabled = {on} WHERE tenant_id = '{f.Nour.Id}' AND key = 'ai.mapping'", conn);
            Assert.Equal(1, await cmd.ExecuteNonQueryAsync());
        }
        await Flag(false);
        try
        {
            Assert.Equal("feature_disabled", await Error(await C(Omar).GetAsync("/api/v1/mapping-suggestions?status=new"), HttpStatusCode.Forbidden));
            Assert.Equal("feature_disabled", await Error(await C(Omar).PostAsJsonAsync("/api/v1/mapping-suggestions/accept-bulk", new { minConfidence = 85 }), HttpStatusCode.Forbidden));
            Assert.False((await Json(await C(Omar).GetAsync("/api/v1/coverage/summary"))).GetProperty("aiEnabled").GetBoolean());
        }
        finally { await Flag(true); }
        await Json(await C(Omar).GetAsync("/api/v1/mapping-suggestions?status=new"));
    }

    [Fact]
    public async Task External_grc_references_are_stored_verbatim_and_links_must_be_https()
    {
        var fw = Id(await NewFrameworkAsync());
        var dom = await DomainAsync(fw, "R1", "Refs");
        var ctl = Id(await ControlAsync(fw, dom, "RF-1"));
        var m = await Json(await C(Omar).PostAsJsonAsync("/api/v1/mappings", new { controlId = ctl, documentId = await DocumentIdAsync("POL-IS-0001"), coverage = "full" }));

        var saved = await Json(await C(Omar).PatchAsJsonAsync($"/api/v1/mappings/{Id(m)}", new { externalRefs = new[] { " RISK-0142 ", "https://grc.example.com/risks/142", "RISK-0142" } }));
        Assert.Equal(["RISK-0142", "https://grc.example.com/risks/142"], saved.GetProperty("externalRefs").EnumerateArray().Select(x => x.GetString()).ToArray());

        Assert.Equal("validation_failed", await Error(await C(Omar).PatchAsJsonAsync($"/api/v1/mappings/{Id(m)}", new { externalRefs = new[] { "http://grc.example.com/r/1" } }), HttpStatusCode.BadRequest));
        Assert.Equal("validation_failed", await Error(await C(Omar).PatchAsJsonAsync($"/api/v1/mappings/{Id(m)}", new { externalRefs = new[] { "javascript://x" } }), HttpStatusCode.BadRequest));
        Assert.Equal("validation_failed", await Error(await C(Omar).PatchAsJsonAsync($"/api/v1/mappings/{Id(m)}",
            new { externalRefs = Enumerable.Range(1, 11).Select(i => $"RISK-{i:0000}").ToArray() }), HttpStatusCode.BadRequest));

        // The control page lists them with the mapping.
        var ev = await Json(await C(Lina).GetAsync($"/api/v1/controls/RF-1"));
        Assert.Contains("RISK-0142", ev.GetRawText());
    }

    // ── evidence ──

    [Fact]
    public async Task Evidence_pack_downloads_as_pdf_and_csv_and_is_audited()
    {
        var before = await Count("SELECT count(*) FROM kernel.audit_event WHERE action = 'export.control_evidence'");
        var pdf = await C(Lina).GetAsync("/api/v1/controls/CSC-2-2/evidence.pdf");
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString((await pdf.Content.ReadAsByteArrayAsync())[..4]));
        var csv = await (await C(Lina).GetAsync("/api/v1/controls/CSC-2-2/evidence.csv")).Content.ReadAsStringAsync();
        Assert.Contains("POL-IT-0012", csv);
        Assert.Equal(before + 2, await Count("SELECT count(*) FROM kernel.audit_event WHERE action = 'export.control_evidence'"));
        Assert.Equal(HttpStatusCode.Forbidden, (await C(Sara).GetAsync("/api/v1/controls/CSC-2-2/evidence.pdf")).StatusCode);
    }

    // ── events and isolation ──

    [Fact]
    public async Task Publication_events_recompute_and_redelivery_changes_nothing()
    {
        var doc = await DocumentIdAsync("POL-IT-0012");
        var before = (await Json(await C(Omar).GetAsync("/api/v1/coverage/heatmap"))).GetRawText();
        await using (var scope = await f.TenantScope(f.Nour))
        {
            var handler = scope.ServiceProvider.GetRequiredService<PublicationEffects>();
            var evt = new RetireUndone(doc, Guid.NewGuid());
            await handler.HandleAsync(evt, default);
            await handler.HandleAsync(evt, default);
        }
        Assert.Equal(before, (await Json(await C(Omar).GetAsync("/api/v1/coverage/heatmap"))).GetRawText());
    }

    [Fact]
    public async Task Another_tenant_sees_none_of_nours_frameworks()
    {
        var other = await f.Client(tenant: "test-b", user: Omar).GetAsync("/api/v1/frameworks");
        if (other.StatusCode == HttpStatusCode.OK)
            Assert.DoesNotContain((await Json(other)).GetProperty("items").EnumerateArray(), i => i.GetProperty("short").GetString() == "CSCF");
        else Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
        Assert.Equal(0, await f.ScalarAsync("SELECT count(*) FROM cmp.framework WHERE short = 'CSCF'", f.TestB.Id, f.AppConnectionString));
    }
}
