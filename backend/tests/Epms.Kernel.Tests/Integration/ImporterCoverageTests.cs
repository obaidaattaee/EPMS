using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Epms.Kernel.Imports;
using Epms.Modules.Authoring.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// SDC-24 "every data type importable" (gap G-X-1): the importers added for configuration, workflow, notification, review, speak-up, framework,
/// learning, template and translation data. Each runs the real pipeline (upload, dry run with row errors, background commit) and a re-run of the
/// same file is all "unchanged". Writes go to tenant "test-b" except where only the nour seed has the data, which is then restored.
/// </summary>
[Collection("epms")]
public sealed class ImporterCoverageTests(EpmsFixture f)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private HttpClient C(string tenant, string user, string permissions)
    {
        var c = f.Client(tenant: tenant, user: user);
        c.DefaultRequestHeaders.Add("X-Dev-Permissions", permissions);
        return c;
    }

    private static byte[] Workbook(IEnumerable<string?[]> rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("data");
        var r = 1;
        foreach (var row in rows)
        {
            for (var col = 0; col < row.Length; col++) ws.Cell(r, col + 1).SetValue(row[col] ?? "");
            r++;
        }
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private sealed record Run(string Id, int Create, int Update, int Unchanged, int Error, IReadOnlyList<string> ErrorCodes);

    private async Task<Run> DryRunAsync(HttpClient c, string importer, IEnumerable<string?[]> rows)
    {
        var fileId = await FilePipelineTests.UploadAsync(f, c, "import.xlsx", Workbook(rows), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        var job = await Json(await c.PostAsJsonAsync("/api/v1/kernel/imports", new { importerKey = importer, fileId }));
        var id = job.GetProperty("id").GetString()!;
        var dry = await Json(await c.PostAsync($"/api/v1/kernel/imports/{id}/dry-run", null));
        var counts = dry.GetProperty("counts");
        var errors = await c.GetFromJsonAsync<JsonElement>($"/api/v1/kernel/imports/{id}/errors");
        return new Run(id, counts.GetProperty("create").GetInt32(), counts.GetProperty("update").GetInt32(), counts.GetProperty("unchanged").GetInt32(),
            counts.GetProperty("error").GetInt32(), errors.EnumerateArray().Where(e => e.GetProperty("level").GetString() != "warning")
                .Select(e => e.GetProperty("code").GetString()!).Order().ToList());
    }

    private async Task CommitAsync(HttpClient c, Run run)
    {
        Assert.Equal(HttpStatusCode.Accepted, (await c.PostAsync($"/api/v1/kernel/imports/{run.Id}/commit", null)).StatusCode);
        await f.DrainJobsAsync();
        var done = await c.GetFromJsonAsync<JsonElement>($"/api/v1/kernel/imports/{run.Id}");
        Assert.Equal("done", done.GetProperty("status").GetString());
    }

    private Task<long> CountB(string sql) => f.ScalarAsync(sql.Replace("{t}", f.TestB.Id.ToString()));
    private Task<long> CountNour(string sql) => f.ScalarAsync(sql.Replace("{t}", f.Nour.Id.ToString()));
    private static string Tag() => Guid.NewGuid().ToString("N")[..6];

    [Fact]
    public async Task Every_listed_data_type_has_an_importer()
    {
        await using var scope = await f.TenantScope(f.TestB);
        var keys = scope.ServiceProvider.GetServices<IImporter>().Select(i => i.Key).ToHashSet();
        string[] expected =
        [
            "adm.holidays", "adm.document_types", "adm.metadata_fields", "aut.templates", "ntf.templates", "ntf.preferences", "loc.translations",
            "wf.templates", "wf.delegations", "rev.schedules", "rev.legal_holds", "vio.categories", "cmp.equivalences", "trn.learning_aids",
        ];
        Assert.All(expected, k => Assert.Contains(k, keys));
        // Every importer names a permission (never a role, SDC-23) and labels in both languages.
        Assert.All(scope.ServiceProvider.GetServices<IImporter>(), i => Assert.False(string.IsNullOrWhiteSpace(i.Permission + i.LabelEn + i.LabelAr)));
    }

    [Fact]
    public async Task Holidays_import_creates_updates_and_reruns_unchanged()
    {
        var c = C("test-b", "u05", "config.documents");
        var t = Tag();
        string?[] header = ["name_en", "name_ar", "from", "to", "recurring_hijri"];
        List<string?[]> rows = [ header, [$"Imported day {t}", "يوم مستورد", "2031-02-22", null, "no"], [$"Imported week {t}", "أسبوع مستورد", "2031-04-01", "2031-04-05", "yes"],
            [$"Backwards {t}", "معكوس", "2031-05-10", "2031-05-01", null] ];
        var run = await DryRunAsync(c, "adm.holidays", rows);
        Assert.Equal((2, 1), (run.Create, run.Error));
        Assert.Equal(["before_from"], run.ErrorCodes);
        await CommitAsync(c, run);
        Assert.Equal(2, await CountB($"SELECT count(*) FROM adm.holiday WHERE tenant_id = '{{t}}' AND name_en LIKE '% {t}'"));
        Assert.Equal(1, await CountB($"SELECT count(*) FROM adm.holiday WHERE tenant_id = '{{t}}' AND name_en = 'Imported week {t}' AND recurring_hijri AND date_to = '2031-04-05'"));

        var again = await DryRunAsync(c, "adm.holidays", rows.Take(3));
        Assert.Equal((0, 0, 2), (again.Create, again.Update, again.Unchanged));
        var changed = await DryRunAsync(c, "adm.holidays", [header, [$"Imported day {t}", "يوم مستورد", "2031-02-22", "2031-02-23", "no"]]);
        Assert.Equal(1, changed.Update);
        await CommitAsync(c, changed);
        Assert.Equal(1, await CountB($"SELECT count(*) FROM adm.holiday WHERE tenant_id = '{{t}}' AND name_en = 'Imported day {t}' AND date_to = '2031-02-23'"));
    }

    [Fact]
    public async Task Locations_and_job_titles_import_and_rerun_unchanged()
    {
        // G-M02-4: commit and an idempotent re-run for the org-structure importers.
        var c = C("test-b", "u09", "config.org");
        var t = Tag();
        List<string?[]> locations = [["name_en", "name_ar", "city", "country", "time_zone"],
            [$"Site {t}", "موقع", "Jeddah", "SA", "Asia/Riyadh"], [$"Bad {t}", "سيئ", null, null, "Mars/Olympus"]];
        var run = await DryRunAsync(c, "adm.locations", locations);
        Assert.Equal((1, 1), (run.Create, run.Error));
        Assert.Equal(["unknown_time_zone"], run.ErrorCodes);
        await CommitAsync(c, run);
        Assert.Equal(1, await CountB($"SELECT count(*) FROM adm.location WHERE tenant_id = '{{t}}' AND name_en = 'Site {t}' AND city = 'Jeddah'"));
        var again = await DryRunAsync(c, "adm.locations", locations.Take(2));
        Assert.Equal((0, 0, 1), (again.Create, again.Update, again.Unchanged));

        List<string?[]> titles = [["name_en", "name_ar"], [$"Auditor {t}", "مدقق"], [$"Analyst {t}", "محلل"]];
        var jt = await DryRunAsync(c, "adm.job_titles", titles);
        Assert.Equal(2, jt.Create);
        await CommitAsync(c, jt);
        Assert.Equal(2, await CountB($"SELECT count(*) FROM adm.job_title WHERE tenant_id = '{{t}}' AND name_en LIKE '% {t}' AND source = 'import'"));
        var jt2 = await DryRunAsync(c, "adm.job_titles", titles);
        Assert.Equal((0, 0, 2), (jt2.Create, jt2.Update, jt2.Unchanged));
        var renamed = await DryRunAsync(c, "adm.job_titles", [["name_en", "name_ar"], [$"Auditor {t}", "مدقق داخلي"]]);
        Assert.Equal(1, renamed.Update);
    }

    [Fact]
    public async Task Categories_and_tags_import_and_rerun_unchanged()
    {
        // G-M02-4: the taxonomy importer commits categories and tags and a re-run changes nothing.
        var c = C("test-b", "u05", "config.documents");
        var t = Tag();
        List<string?[]> rows = [["kind", "key", "name_en", "name_ar", "icon", "tone"],
            ["category", $"imp-{t}", $"Imported {t}", "مستوردة", "shield", "t-navy"], ["tag", $"tag-{t}", null, null, null, null],
            ["category", $"nameless-{t}", null, null, null, null]];
        var run = await DryRunAsync(c, "adm.taxonomy", rows);
        Assert.Equal((2, 1), (run.Create, run.Error));
        await CommitAsync(c, run);
        Assert.Equal(1, await CountB($"SELECT count(*) FROM adm.category WHERE tenant_id = '{{t}}' AND key = 'imp-{t}'"));
        Assert.Equal(1, await CountB($"SELECT count(*) FROM adm.tag WHERE tenant_id = '{{t}}' AND value = 'tag-{t}'"));
        var again = await DryRunAsync(c, "adm.taxonomy", rows.Take(3));
        Assert.Equal((0, 0, 2), (again.Create, again.Update, again.Unchanged));
    }

    private async Task<string> ImportTypeAsync(HttpClient c, string code)
    {
        var run = await DryRunAsync(c, "adm.document_types", [["code", "name_en", "name_ar"], [code, $"Type {code}", $"نوع {code}"]]);
        if (run.Create > 0) await CommitAsync(c, run);
        return code;
    }

    [Fact]
    public async Task Document_types_and_metadata_fields_import_with_parents_first_and_rerun_unchanged()
    {
        var c = C("test-b", "u05", "config.documents");
        // Two letters A–Z per run so codes stay unique within the 2–4 capital-letter rule.
        var s = new string(Tag().Select(ch => (char)('A' + ch % 26)).Take(2).ToArray());
        var (child, parent) = ($"Q{s}", $"J{s}");
        string?[] header = ["code", "name_en", "name_ar", "parent_codes", "review_months", "publish_rule", "metadata_fields"];
        List<string?[]> rows = [
            header,
            [child, "Child type", "نوع فرعي", parent, "6", "all_translations_current", null], // parent defined further down
            [parent, "Parent type", "نوع أم", null, null, null, null],
            [$"X{s}", "Orphan", "يتيم", "NOPE", null, null, null],
            [$"Y{s}", "Bad field", "حقل خطأ", null, null, null, "no_such_field"],
            [$"Z{s}", "Bad rule", "قاعدة خطأ", null, "99", "sometimes", null],
        ];
        var run = await DryRunAsync(c, "adm.document_types", rows);
        Assert.Equal((2, 3), (run.Create, run.Error));
        Assert.Equal(["invalid_publish_rule", "out_of_range", "unknown_field", "unknown_parent"], run.ErrorCodes);
        await CommitAsync(c, run);
        var types = await c.GetFromJsonAsync<JsonElement>("/api/v1/adm/document-types");
        var imported = types.EnumerateArray().Single(x => x.GetProperty("code").GetString() == child);
        Assert.Equal([parent], imported.GetProperty("parentTypeCodes").EnumerateArray().Select(p => p.GetString()));
        Assert.Equal(6, imported.GetProperty("reviewMonths").GetInt32());
        Assert.Equal("{TYPE}-{DEPT}-{####}", imported.GetProperty("idPattern").GetString());
        var again = await DryRunAsync(c, "adm.document_types", rows.Take(3));
        Assert.Equal((0, 2), (again.Create, again.Unchanged));

        var key = $"imp_{Tag()}";
        string?[] fh = ["key", "label_en", "label_ar", "type", "options", "required", "applies_to"];
        List<string?[]> fields = [
            fh,
            [key, $"Risk tier {key}", "مستوى الخطر", "single_select", "low|Low|منخفض; high|High|مرتفع", "yes", child],
            [key + "_x", $"Broken {key}", "معطوب", "single_select", "low-Low", null, null],
            [key + "_y", $"Odd {key}", "غريب", "colour", null, null, null],
        ];
        var fr = await DryRunAsync(c, "adm.metadata_fields", fields);
        Assert.Equal((1, 2), (fr.Create, fr.Error));
        Assert.Equal(["invalid_options", "invalid_type"], fr.ErrorCodes);
        await CommitAsync(c, fr);
        var all = await c.GetFromJsonAsync<JsonElement>("/api/v1/adm/metadata-fields");
        var field = all.EnumerateArray().Single(x => x.GetProperty("key").GetString() == key);
        Assert.Equal(["low", "high"], field.GetProperty("options").EnumerateArray().Select(o => o.GetProperty("value").GetString()));
        Assert.Equal([child], field.GetProperty("appliesToTypeCodes").EnumerateArray().Select(o => o.GetString()));
        Assert.Equal(1, (await DryRunAsync(c, "adm.metadata_fields", fields.Take(2))).Unchanged);
    }

    [Fact]
    public async Task Document_templates_import_merges_sections_into_one_new_version()
    {
        var c = C("test-b", "u05", "config.documents");
        var s = new string(Tag().Select(ch => (char)('A' + ch % 26)).Take(3).ToArray());
        var type = await ImportTypeAsync(c, $"T{s}");
        string?[] header = ["type_code", "section_key", "title_en", "title_ar", "guidance_en", "mandatory"];
        List<string?[]> rows = [
            header,
            [type, "purpose", "Purpose", "الغرض", "Why it exists", "yes"],
            [type, "scope", "Scope", "النطاق", null, "no"],
            ["NOPE", "purpose", "Purpose", "الغرض", null, null],
            [type, "Bad Key!", "Bad", "سيئ", null, null],
        ];
        var run = await DryRunAsync(c, "aut.templates", rows);
        Assert.Equal((2, 2), (run.Create, run.Error));
        Assert.Equal(["invalid_key", "unknown_type"], run.ErrorCodes);
        await CommitAsync(c, run);
        Assert.Equal(1, await CountB($"SELECT count(*) FROM aut.template WHERE tenant_id = '{{t}}' AND type_code = '{type}' AND active AND version = 1"));
        Assert.Equal(2, await CountB($"SELECT count(*) FROM aut.template_section s JOIN aut.template t ON t.id = s.template_id WHERE t.tenant_id = '{{t}}' AND t.type_code = '{type}' AND t.active"));

        // A changed title adds version 2 and keeps the other section; the same file again changes nothing.
        var next = await DryRunAsync(c, "aut.templates", [header, [type, "scope", "Scope and audience", "النطاق والجمهور", null, "no"]]);
        Assert.Equal(1, next.Update);
        await CommitAsync(c, next);
        Assert.Equal(1, await CountB($"SELECT count(*) FROM aut.template WHERE tenant_id = '{{t}}' AND type_code = '{type}' AND active AND version = 2"));
        Assert.Equal(2, await CountB($"SELECT count(*) FROM aut.template_section s JOIN aut.template t ON t.id = s.template_id WHERE t.tenant_id = '{{t}}' AND t.type_code = '{type}' AND t.active"));
        Assert.Equal(1, (await DryRunAsync(c, "aut.templates", [header, [type, "scope", "Scope and audience", "النطاق والجمهور", null, "no"]])).Unchanged);
    }

    [Fact]
    public async Task Speak_up_categories_import_by_english_name()
    {
        var c = C("test-b", "u09", "vio.configure");
        var t = Tag();
        string?[] header = ["name_en", "name_ar", "active", "sort"];
        List<string?[]> rows = [ header, [$"Gifts {t}", "الهدايا", "yes", "500"], [$"Fraud {t}", "الاحتيال", null, null], [$"Nameless {t}", null, null, null] ];
        var run = await DryRunAsync(c, "vio.categories", rows);
        Assert.Equal((2, 1), (run.Create, run.Error));
        await CommitAsync(c, run);
        Assert.Equal(2, await CountB($"SELECT count(*) FROM vio.category WHERE tenant_id = '{{t}}' AND name_en LIKE '% {t}'"));
        Assert.Equal(1, await CountB($"SELECT count(*) FROM vio.category WHERE tenant_id = '{{t}}' AND name_en = 'Gifts {t}' AND sort = 500 AND key LIKE 'gifts_%'"));
        Assert.Equal(2, (await DryRunAsync(c, "vio.categories", rows.Take(3))).Unchanged);
        var off = await DryRunAsync(c, "vio.categories", [header, [$"Fraud {t}", "الاحتيال", "no", null]]);
        Assert.Equal(1, off.Update);
        await CommitAsync(c, off);
        Assert.Equal(1, await CountB($"SELECT count(*) FROM vio.category WHERE tenant_id = '{{t}}' AND name_en = 'Fraud {t}' AND NOT active"));
    }

    [Fact]
    public async Task Notification_templates_and_preferences_import_with_catalogue_rules()
    {
        var c = C("test-b", "u05", "config.documents,users.manage");
        const string evt = "quiz.failed_max_attempts";
        string?[] header = ["event_key", "channel", "subject_en", "subject_ar", "body_en", "body_ar"];
        List<string?[]> rows = [
            header,
            [evt, "email", "{{employee.name}} used every attempt", "{{employee.name}} استنفد المحاولات", "Score {{score}}.", "الدرجة {{score}}."],
            [evt, "inapp", "Hello {{nope}}", "مرحبا", "x", "س"],
            ["no.such.event", "email", "x", "س", "x", "س"],
        ];
        var run = await DryRunAsync(c, "ntf.templates", rows);
        Assert.Equal(2, run.Error);
        Assert.Equal(["event_not_found", "unknown_placeholder"], run.ErrorCodes);
        await CommitAsync(c, run);
        // The platform default is kept as version 1, the imported text is version 2.
        Assert.Equal(2, await CountB($"SELECT count(*) FROM ntf.template WHERE tenant_id = '{{t}}' AND event_key = '{evt}' AND channel = 'email'"));
        Assert.Equal(1, await CountB($"SELECT count(*) FROM ntf.template WHERE tenant_id = '{{t}}' AND event_key = '{evt}' AND channel = 'email' AND version = 2 AND subject_en LIKE '%every attempt'"));
        Assert.Equal(1, (await DryRunAsync(c, "ntf.templates", rows.Take(2))).Unchanged);

        string?[] ph = ["email", "category", "channel", "enabled", "frequency"];
        List<string?[]> prefs = [
            ph,
            ["u02@test-b.example", "publication", "email", "yes", "digest"],
            ["u02@test-b.example", "attestation", "email", "no", null],    // mandatory: stays on
            ["nobody@test-b.example", "review", "email", "no", null],
            ["u02@test-b.example", "gossip", "email", "no", null],
        ];
        var p = await DryRunAsync(c, "ntf.preferences", prefs);
        Assert.Equal(3, p.Error);
        Assert.Equal(["mandatory_category", "unknown_category", "user_not_found"], p.ErrorCodes);
        await CommitAsync(c, p);
        Assert.Equal(1, await CountB("SELECT count(*) FROM ntf.preference p JOIN iam.\"user\" u ON u.id = p.user_id WHERE p.tenant_id = '{t}' AND u.email = 'u02@test-b.example' AND p.category = 'publication' AND p.channel = 'email' AND p.enabled AND p.frequency = 'digest'"));
        Assert.Equal(1, (await DryRunAsync(c, "ntf.preferences", prefs.Take(2))).Unchanged);
    }

    [Fact]
    public async Task Workflow_templates_import_as_drafts_and_never_publish()
    {
        var c = C("test-b", "u05", "config.documents");
        var key = $"imported-flow-{Tag()}";
        const string good = "{\"nodes\":[{\"id\":\"s1\",\"kind\":\"step\",\"nameEn\":\"Check\",\"nameAr\":\"تحقق\",\"slaDays\":2,\"assignee\":{\"type\":\"head\",\"unit\":\"document\"}}]}";
        const string noAssignee = "{\"nodes\":[{\"id\":\"s1\",\"kind\":\"step\",\"nameEn\":\"Check\",\"nameAr\":\"تحقق\",\"slaDays\":2}]}";
        string?[] header = ["key", "name_en", "name_ar", "graph", "selector", "priority"];
        List<string?[]> rows = [
            header,
            [key, "Imported flow", "مسار مستورد", good, "{\"docTypes\":[\"POL\"]}", "700"],
            [key + "-b", "Broken", "معطوب", "{not json", null, null],
            [key + "-c", "No assignee", "بلا مكلّف", noAssignee, null, null],
        ];
        var run = await DryRunAsync(c, "wf.templates", rows);
        Assert.Equal((1, 2), (run.Create, run.Error));
        Assert.Contains("invalid_json", run.ErrorCodes);
        Assert.Contains("missing_assignee", run.ErrorCodes);
        try
        {
            await CommitAsync(c, run);
            Assert.Equal(1, await CountB($"SELECT count(*) FROM wf.template WHERE tenant_id = '{{t}}' AND key = '{key}'"));
            Assert.Equal(1, await CountB($"SELECT count(*) FROM wf.template WHERE tenant_id = '{{t}}' AND key = '{key}' AND status = 'draft' AND current_version = 0"));
            Assert.Equal(1, await CountB($"SELECT count(*) FROM wf.template WHERE tenant_id = '{{t}}' AND key = '{key}' AND priority = 700 AND draft_dirty"));
            Assert.Equal(0, await CountB($"SELECT count(*) FROM wf.template_version v JOIN wf.template t ON t.id = v.template_id WHERE t.tenant_id = '{{t}}' AND t.key = '{key}'"));
            Assert.Equal(1, (await DryRunAsync(c, "wf.templates", rows.Take(2))).Unchanged);
        }
        finally
        {
            // test-b has no workflow templates by design (WfTests checks tenant isolation against it).
            await CountB($"DELETE FROM wf.template WHERE tenant_id = '{{t}}' AND key = '{key}'");
        }
    }

    [Fact]
    public async Task Delegations_import_with_the_screen_rules()
    {
        var c = C("nour", "u06", "config.org");
        string?[] header = ["from_email", "to_email", "starts_on", "ends_on", "note"];
        List<string?[]> rows = [
            header,
            ["yousef.almalki@nour.example", "turki.alanazi@nour.example", "2031-03-01", "2031-03-10", "Leave"],
            ["yousef.almalki@nour.example", "turki.alanazi@nour.example", "2031-03-05", "2031-03-12", null],   // overlaps the first
            ["yousef.almalki@nour.example", "sara.alqahtani@nour.example", "2031-06-01", "2031-06-02", null], // not an approver
            ["yousef.almalki@nour.example", "nobody@nour.example", "2031-07-01", "2031-07-02", null],
            ["yousef.almalki@nour.example", "turki.alanazi@nour.example", "2020-01-01", "2020-01-02", null],
        ];
        try
        {
            var run = await DryRunAsync(c, "wf.delegations", rows);
            Assert.Equal((1, 4), (run.Create, run.Error));
            Assert.Equal(["delegate_ineligible", "delegation_overlap", "range_in_past", "user_not_found"], run.ErrorCodes);
            await CommitAsync(c, run);
            Assert.Equal(1, await CountNour("SELECT count(*) FROM wf.delegation WHERE tenant_id = '{t}' AND starts_on = '2031-03-01' AND ends_on = '2031-03-10' AND note = 'Leave'"));
            Assert.Equal(1, (await DryRunAsync(c, "wf.delegations", rows.Take(2))).Unchanged);
        }
        finally
        {
            await CountNour("DELETE FROM wf.delegation WHERE tenant_id = '{t}' AND starts_on >= '2031-01-01'");
        }
    }

    [Fact]
    public async Task Legal_holds_import_places_active_holds_and_never_releases()
    {
        var c = C("test-b", "u09", "retention.legal_hold");
        var t = Tag();
        string?[] header = ["name_en", "matter_ref", "scope_type", "scope_ref", "reason"];
        List<string?[]> rows = [
            header,
            [$"Matter {t}", "LEG-1", "tenant", null, "Preserve everything for the audit"],
            [$"Doc {t}", null, "document", "POL-XX-9999", "Preserve for litigation"],
            [$"Short {t}", null, "tenant", null, "too short"],
            [$"Odd {t}", null, "galaxy", null, "Preserve for litigation"],
        ];
        var run = await DryRunAsync(c, "rev.legal_holds", rows);
        Assert.Equal((1, 3), (run.Create, run.Error));
        Assert.Equal(["hold_reason_required", "hold_scope_invalid", "hold_scope_ref_invalid"], run.ErrorCodes);
        try
        {
            await CommitAsync(c, run);
            Assert.Equal(1, await CountB($"SELECT count(*) FROM rev.legal_hold WHERE tenant_id = '{{t}}' AND name_en = 'Matter {t}' AND released_at IS NULL AND matter_ref = 'LEG-1'"));
            Assert.Equal(1, (await DryRunAsync(c, "rev.legal_holds", rows.Take(2))).Unchanged);
        }
        finally
        {
            // A tenant-wide hold would stop retention in test-b for the other tests.
            await CountB($"UPDATE rev.legal_hold SET released_at = now(), released_by = '00000000-0000-0000-0000-000000000001', release_reason = 'test cleanup' WHERE tenant_id = '{{t}}' AND name_en = 'Matter {t}'");
        }
    }

    [Fact]
    public async Task Equivalences_import_as_unordered_pairs_and_recompute_coverage()
    {
        var c = C("nour", "u06", "cmp.manage_mapping");
        async Task<(Guid Id, string Short)> FrameworkAsync()
        {
            var shortCode = "E" + Tag().ToUpperInvariant();
            var fw = await Json(await c.PostAsJsonAsync("/api/v1/frameworks", new
            {
                @short = shortCode, nameEn = "Import framework", nameAr = "إطار استيراد", authorityEn = "Test", authorityAr = "اختبار", version = "1.0",
                kind = "regulatory", color = "#00869B",
            }));
            var id = fw.GetProperty("id").GetGuid();
            var dom = (await Json(await c.PostAsJsonAsync($"/api/v1/frameworks/{id}/domains", new { code = "d", nameEn = "D", nameAr = "د" }))).GetProperty("id").GetGuid();
            foreach (var code in new[] { "C-1", "C-2" })
                await Json(await c.PostAsJsonAsync($"/api/v1/frameworks/{id}/controls", new { code, domainId = dom, titleEn = $"Control {code}", titleAr = "ضابط", textEn = "Requirement" }));
            return (id, shortCode);
        }
        var (_, a) = await FrameworkAsync();
        var (_, b) = await FrameworkAsync();
        string?[] header = ["framework_a", "control_a", "framework_b", "control_b", "basis_en"];
        List<string?[]> rows = [
            header,
            [a, "C-1", b, "C-1", "Same requirement"],
            [a, "C-1", a, "C-2", null],
            [a, "C-9", b, "C-2", null],
        ];
        var run = await DryRunAsync(c, "cmp.equivalences", rows);
        Assert.Equal((1, 2), (run.Create, run.Error));
        Assert.Equal(["control_not_found", "equivalence_same_framework"], run.ErrorCodes);
        await CommitAsync(c, run);
        var list = await c.GetFromJsonAsync<JsonElement>("/api/v1/coverage/equivalences");
        Assert.Single(list.GetProperty("items").EnumerateArray(), e => e.GetProperty("a").GetProperty("frameworkShort").GetString() == a
            && e.GetProperty("b").GetProperty("frameworkShort").GetString() == b && e.GetProperty("basisEn").GetString() == "Same requirement");
        // B≡A is the same pair: unchanged.
        Assert.Equal(1, (await DryRunAsync(c, "cmp.equivalences", [header, [b, "C-1", a, "C-1", "Same requirement"]])).Unchanged);
    }

    [Fact]
    public async Task Review_schedules_import_a_last_review_date_for_published_documents_only()
    {
        var c = C("nour", "u06", "review.configure");
        // A published document whose review has no open cycle, so moving its anchor changes nothing else; the old anchor is restored.
        await using var conn = new Npgsql.NpgsqlConnection(f.SuperConnectionString);
        await conn.OpenAsync();
        await using var pick = new Npgsql.NpgsqlCommand($"""
            SELECT d.code, s.anchor_date, s.frequency_months, s.frequency_source FROM rev.review_schedule s JOIN lib.document d ON d.id = s.document_id
            WHERE s.tenant_id = '{f.Nour.Id}' AND s.frequency_source = 'type_default'
              AND NOT EXISTS (SELECT 1 FROM rev.review_cycle y WHERE y.document_id = s.document_id AND y.status = 'open')
            ORDER BY d.code LIMIT 1
            """, conn);
        string code; DateOnly anchor;
        await using (var r = await pick.ExecuteReaderAsync())
        {
            Assert.True(await r.ReadAsync());
            (code, anchor) = (r.GetString(0), r.GetFieldValue<DateOnly>(1));
        }
        string?[] header = ["document_code", "frequency_months", "last_reviewed", "reason"];
        var moved = anchor.AddDays(-10).ToString("yyyy-MM-dd");
        List<string?[]> rows = [
            header,
            [code, null, moved, null],
            ["POL-XX-9999", "12", null, null],
            ["POL-XX-9998", null, null, null], // nothing to change
        ];
        var run = await DryRunAsync(c, "rev.schedules", rows);
        Assert.Equal((1, 2), (run.Update, run.Error));
        Assert.Equal(["document_not_found", "nothing_to_change"], run.ErrorCodes);
        try
        {
            await CommitAsync(c, run);
            Assert.Equal(1, await CountNour($"SELECT count(*) FROM rev.review_schedule s JOIN lib.document d ON d.id = s.document_id WHERE s.tenant_id = '{{t}}' AND d.code = '{code}' AND s.anchor_date = '{moved}'"));
            Assert.Equal(1, await CountNour($"SELECT count(*) FROM rev.review_schedule s JOIN lib.document d ON d.id = s.document_id WHERE s.tenant_id = '{{t}}' AND d.code = '{code}' AND s.next_review_date = d.next_review_date"));
            Assert.Equal(1, (await DryRunAsync(c, "rev.schedules", rows.Take(2))).Unchanged);
        }
        finally
        {
            var back = await DryRunAsync(c, "rev.schedules", [header, [code, null, anchor.ToString("yyyy-MM-dd"), null]]);
            await CommitAsync(c, back);
        }
    }

    // ── draft-based importers: a fresh draft in test-b with English master and an Arabic translation required ──

    private async Task<(string Code, Guid VersionId, IReadOnlyList<ClauseInfo> Clauses)> NewDraftAsync()
    {
        var t = f.TestB.Id;
        await f.ScalarAsync($"INSERT INTO adm.category (id, tenant_id, key, name_en, name_ar, created_at, updated_at) SELECT gen_random_uuid(), '{t}', 'imp-lab', 'Import lab', 'مختبر الاستيراد', now(), now() WHERE NOT EXISTS (SELECT 1 FROM adm.category WHERE tenant_id = '{t}' AND key = 'imp-lab')");
        await f.ScalarAsync($"INSERT INTO adm.org_unit (id, tenant_id, code, name_en, name_ar, created_at, updated_at) SELECT gen_random_uuid(), '{t}', 'ILAB', 'Import lab', 'مختبر الاستيراد', now(), now() WHERE NOT EXISTS (SELECT 1 FROM adm.org_unit WHERE tenant_id = '{t}' AND code = 'ILAB')");
        var author = f.Client(tenant: "test-b", user: "u03");
        var catalog = await author.GetFromJsonAsync<JsonElement>("/api/v1/lib/catalog");
        var category = catalog.GetProperty("categories").EnumerateArray().First(x => x.GetProperty("key").GetString() == "imp-lab").GetProperty("id").GetGuid();
        var created = await Json(await author.PostAsJsonAsync("/api/v1/aut/drafts", new
        {
            typeCode = "POL", start = "template",
            meta = new { titleEn = "Import lab policy " + Tag(), titleAr = "سياسة مختبر الاستيراد", categoryId = category, departmentCode = "ILAB", classification = "internal", masterLanguage = "en" },
        }));
        var docId = created.GetProperty("documentId").GetGuid();
        var versionId = created.GetProperty("versionId").GetGuid();
        await f.ScalarAsync($"UPDATE lib.document SET languages = ARRAY['en','ar'] WHERE id = '{docId}'");
        var me = (await author.GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetGuid();
        await using var scope = await f.TenantScope(f.TestB);
        var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var keys = (await store.GetClausesAsync(versionId, "en", default)).Where(x => !x.IsHeading).Select(x => x.StableKey).ToList();
        for (var i = 0; i < keys.Count; i++)
            await scope.ServiceProvider.GetRequiredService<IClauseEditor>().UpsertClauseAsync(versionId, "en", keys[i],
                new JsonArray(new JsonObject { ["type"] = "text", ["text"] = $"Rule {i + 1} applies to everyone." }), me, default);
        var code = (await author.GetFromJsonAsync<JsonElement>($"/api/v1/lib/documents/{docId}")).GetProperty("document").GetProperty("code").GetString()!;
        return (code, versionId, (await store.GetClausesAsync(versionId, "en", default)).Where(x => !x.IsHeading).ToList());
    }

    [Fact]
    public async Task Clause_translations_import_into_the_draft_and_start_the_translation()
    {
        var (code, versionId, clauses) = await NewDraftAsync();
        var c = f.Client(tenant: "test-b", user: "u03");
        string?[] header = ["document_code", "language", "clause", "text"];
        List<string?[]> rows = [
            header,
            [code, "ar", clauses[0].Number, "القاعدة الأولى تنطبق على الجميع."],
            [code, "ar", clauses[1].Number, "القاعدة الثانية تنطبق على الجميع."],
            [code, "en", clauses[0].Number, "Master text"],
            [code, "ar", "99.9", "لا يوجد"],
            [code, "fr", clauses[0].Number, "Non"],
        ];
        var run = await DryRunAsync(c, "loc.translations", rows);
        Assert.Equal((2, 3), (run.Create, run.Error));
        Assert.Equal(["clause_not_found", "master_language", "unknown_language"], run.ErrorCodes);
        await CommitAsync(c, run);
        await using (var scope = await f.TenantScope(f.TestB))
        {
            var ar = await scope.ServiceProvider.GetRequiredService<IContentStore>().GetClausesAsync(versionId, "ar", default);
            Assert.Equal("القاعدة الأولى تنطبق على الجميع.", ar.First(x => x.StableKey == clauses[0].StableKey).TextPlain);
        }
        Assert.Equal(1, await CountB($"SELECT count(*) FROM loc.translation WHERE tenant_id = '{{t}}' AND version_id = '{versionId}' AND language = 'ar'"));
        Assert.Equal(2, (await DryRunAsync(c, "loc.translations", rows.Take(3))).Unchanged);
    }

    [Fact]
    public async Task Learning_aids_import_summary_highlights_and_faq_with_arabic_when_required()
    {
        var (code, versionId, _) = await NewDraftAsync();
        var c = f.Client(tenant: "test-b", user: "u03");
        string?[] header = ["document_code", "kind", "question_en", "question_ar", "text_en", "text_ar"];
        List<string?[]> rows = [
            header,
            [code, "summary", null, null, "What this policy is about.", "عمّ تتحدث هذه السياسة."],
            [code, "highlight", null, null, "Lock your screen.", "أقفل شاشتك."],
            [code, "highlight", null, null, "Report incidents.", "أبلغ عن الحوادث."],
            [code, "faq", "Can I work remotely?", "هل يمكنني العمل عن بعد؟", "Yes, with the VPN.", "نعم، عبر الشبكة الافتراضية."],
            [code, "faq", "No Arabic?", null, "Missing.", null],
            [code, "poster", null, null, "x", "س"],
        ];
        var run = await DryRunAsync(c, "trn.learning_aids", rows);
        Assert.Equal((4, 2), (run.Create, run.Error));
        Assert.Equal(["kind_invalid", "missing_translation"], run.ErrorCodes);
        await CommitAsync(c, run);
        Assert.Equal(3, await CountB($"SELECT count(*) FROM trn.learning_aid WHERE tenant_id = '{{t}}' AND version_id = '{versionId}'"));
        Assert.Equal(1, await CountB($"SELECT count(*) FROM trn.learning_aid WHERE tenant_id = '{{t}}' AND version_id = '{versionId}' AND kind = 'highlights' AND text_en = E'- Lock your screen.\\n- Report incidents.'"));
        var again = await DryRunAsync(c, "trn.learning_aids", rows.Take(5));
        Assert.Equal((0, 4), (again.Create, again.Unchanged));
    }
}
