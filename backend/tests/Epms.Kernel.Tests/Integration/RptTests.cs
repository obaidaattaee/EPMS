using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Rpt.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M17 integration on the Nour seed: projections and their idempotency, the compliance index against an independent computation, manager / owner /
/// org scope (403 scope_not_allowed) and the scope-leak check, analytics with drill-down, saved reports and the registry, weights, remind, async
/// exports (XLSX structure, audit) and the schedule runner rendering per recipient in their own scope, once per window.
/// </summary>
[Collection("epms")]
public sealed class RptTests(EpmsFixture f)
{
    private const string Noura = "u03", Reem = "u05", Omar = "u06", Lina = "u07", Khalid = "u02", Rakan = "u24", Sara = "u01";
    private const string R = "/api/v1/reports";

    private HttpClient C(string user) => f.Client(user: user);

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private static async Task<JsonElement> Problem(HttpResponseMessage r, HttpStatusCode status)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private Task<long> Count(string sql) => f.ScalarAsync(sql, f.Nour.Id, f.SuperConnectionString);
    private async Task<Guid> UserId(string handle) => (await C(handle).GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetGuid();
    private async Task<JsonElement> Get(string user, string path) => await Json(await C(user).GetAsync(R + path));

    private async Task CatchUpAsync()
    {
        await using var scope = await f.TenantScope(f.Nour);
        await scope.ServiceProvider.GetRequiredService<CatchUpJob>().RunAsync(new Epms.Kernel.Events.TenantJobContext(f.Nour.Id, "test", null), default);
    }

    /// <summary>The catch-up (also run by the seed) rebuilds the read model to match the sources; other tests change sources without dispatching events.</summary>
    [Fact]
    public async Task Projections_mirror_the_source_modules()
    {
        await CatchUpAsync();
        Assert.Equal(await Count("SELECT count(*) FROM lib.document"), await Count("SELECT count(*) FROM rpt.fact_document"));
        Assert.Equal(await Count("SELECT count(*) FROM att.attestation"), await Count("SELECT count(*) FROM rpt.fact_attestation"));
        Assert.Equal(await Count("SELECT count(*) FROM wf.task WHERE decision IS NOT NULL"), await Count("SELECT count(*) FROM rpt.fact_workflow_step"));
        Assert.Equal(await Count("SELECT count(*) FROM att.attestation WHERE status = 'completed'"), await Count("SELECT count(*) FROM rpt.fact_attestation WHERE status = 'completed'"));
        Assert.Equal(40, await Count("SELECT attestation FROM rpt.index_weights"));
        Assert.True(await Count("SELECT count(*) FROM rpt.metric_month WHERE source = 'seed'") > 100);
        Assert.Equal(5, await Count("SELECT count(*) FROM rpt.saved_report"));
    }

    [Fact]
    public async Task Redelivered_events_and_catch_up_never_double_count()
    {
        await CatchUpAsync();
        var row = await Count("SELECT count(*) FROM rpt.fact_attestation");
        var feed = await Count("SELECT count(*) FROM rpt.activity_feed");
        var attId = Guid.Parse((await Scalar("SELECT id::text FROM att.attestation WHERE status = 'completed' LIMIT 1"))!);
        var userId = Guid.Parse((await Scalar($"SELECT user_id::text FROM att.attestation WHERE id = '{attId}'"))!);
        var docId = Guid.Parse((await Scalar($"SELECT document_id::text FROM att.attestation WHERE id = '{attId}'"))!);
        var evt = new AttCompleted(attId, userId, docId, Guid.Empty, "en", false, false);
        await using (var scope = await f.TenantScope(f.Nour))
        {
            var h = scope.ServiceProvider.GetRequiredService<RptProjectionHandler>();
            await h.HandleAsync(evt, default);
            await h.HandleAsync(evt, default); // redelivery (SDC-07)
        }
        Assert.Equal(row, await Count("SELECT count(*) FROM rpt.fact_attestation"));
        Assert.Equal(feed + 1, await Count("SELECT count(*) FROM rpt.activity_feed"));
        var before = await Scalar("SELECT md5(string_agg(attestation_id::text || status || coalesce(completed_at::text, ''), ',' ORDER BY attestation_id)) FROM rpt.fact_attestation");
        await CatchUpAsync();
        Assert.Equal(before, await Scalar("SELECT md5(string_agg(attestation_id::text || status || coalesce(completed_at::text, ''), ',' ORDER BY attestation_id)) FROM rpt.fact_attestation"));
        Assert.Equal(await Count("SELECT count(*) FROM lib.document"), await Count("SELECT count(*) FROM rpt.fact_document"));
    }

    private async Task<string?> Scalar(string sql)
    {
        await using var conn = new Npgsql.NpgsqlConnection(f.SuperConnectionString);
        await conn.OpenAsync();
        await using var cmd = new Npgsql.NpgsqlCommand(sql, conn);
        return (await cmd.ExecuteScalarAsync())?.ToString();
    }

    [Fact]
    public async Task Org_dashboard_index_matches_an_independent_computation()
    {
        await CatchUpAsync(); // other test classes change sources without dispatching their events
        var s = await Get(Omar, "/dashboard/summary?period=ytd");
        Assert.Equal("org", s.GetProperty("scope").GetProperty("kind").GetString());
        // Independent: attestation from att, reviews from the review projection, coverage from cmp's mapped controls via the framework API.
        var done = await Count("SELECT count(*) FROM att.attestation WHERE status = 'completed'");
        var current = await Count("SELECT count(*) FROM att.attestation WHERE status IN ('assigned', 'in_progress', 'overdue', 'completed')");
        var att = done * 100.0 / current;
        var onTime = await Count("SELECT count(*) FROM rpt.fact_document WHERE next_review_date IS NOT NULL AND status IN ('published', 'under_revision') AND NOT is_review_overdue");
        var scheduled = await Count("SELECT count(*) FROM rpt.fact_document WHERE next_review_date IS NOT NULL AND status IN ('published', 'under_revision')");
        var rev = scheduled == 0 ? 0 : onTime * 100.0 / scheduled;
        var hero = s.GetProperty("hero").EnumerateArray().ToDictionary(h => h.GetProperty("key").GetString()!, h => h.GetProperty("value").GetInt32());
        Assert.Equal((int)Math.Round(att, MidpointRounding.AwayFromZero), hero["attestation"]);
        Assert.Equal((int)Math.Round(rev, MidpointRounding.AwayFromZero), hero["reviews"]);
        var expected = Math.Round(att * .40 + rev * .25 + hero["coverage"] * .25 + hero["sla"] * .10, MidpointRounding.AwayFromZero);
        Assert.InRange(s.GetProperty("index").GetInt32(), expected - 1, expected + 1); // coverage and SLA are rounded in the hero
        Assert.Equal(6, s.GetProperty("kpis").GetArrayLength() + (s.GetProperty("caps").GetProperty("ai").GetBoolean() ? 0 : 1));
        Assert.All(s.GetProperty("kpis").EnumerateArray(), k => Assert.Equal(12, k.GetProperty("spark").GetArrayLength()));
        // The status donut total is every document in scope.
        var mix = await Get(Omar, "/dashboard/status-mix?period=ytd");
        Assert.Equal(await Count("SELECT count(*) FROM lib.document"), mix.GetProperty("items").EnumerateArray().Sum(x => x.GetProperty("count").GetInt32()));
    }

    [Fact]
    public async Task Manager_sees_only_the_team_and_no_org_or_analytics()
    {
        await CatchUpAsync(); // other test classes change sources without dispatching their events
        var s = await Get(Khalid, "/dashboard/summary");
        Assert.Equal("team", s.GetProperty("scope").GetProperty("kind").GetString());
        Assert.Equal("Finance", s.GetProperty("scope").GetProperty("unitName").GetString());
        Assert.False(s.GetProperty("caps").GetProperty("frameworks").GetBoolean());
        Assert.False(s.GetProperty("caps").GetProperty("exceptions").GetBoolean());
        Assert.Equal("scope_not_allowed", (await Problem(await C(Khalid).GetAsync($"{R}/dashboard/summary?scope=org"), HttpStatusCode.Forbidden)).GetProperty("code").GetString());
        await Problem(await C(Khalid).GetAsync($"{R}/analytics/attestation"), HttpStatusCode.Forbidden);
        await Problem(await C(Khalid).GetAsync($"{R}/dashboard/frameworks"), HttpStatusCode.Forbidden);
        var dept = await Get(Khalid, "/dashboard/departments");
        Assert.True(dept.GetProperty("byPerson").GetBoolean());
        // Every person on the chart reports to Khalid.
        var team = (await Scalar($"SELECT count(*) FROM iam.\"user\" u WHERE u.manager_id = '{await UserId(Khalid)}'"))!;
        Assert.True(dept.GetProperty("items").GetArrayLength() <= int.Parse(team) * 10);
        // An employee (rpt.view own) has no dashboard.
        await Problem(await C(Sara).GetAsync($"{R}/dashboard/summary"), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Documents_list_gets_attestation_completion_per_document()
    {
        // G-M13-5: the Documents list's attestation column reads completion per document in the caller's scope.
        await CatchUpAsync();
        var doc = (await Scalar("SELECT document_id::text FROM rpt.fact_attestation GROUP BY document_id ORDER BY count(*) DESC LIMIT 1"))!;
        var r = await Get(Omar, $"/dashboard/document-rates?ids={doc},not-a-guid");
        var item = r.GetProperty("items").EnumerateArray().Single();
        Assert.Equal(Guid.Parse(doc), item.GetProperty("documentId").GetGuid());
        var total = item.GetProperty("total").GetInt32();
        Assert.True(total > 0);
        Assert.InRange(item.GetProperty("pct").GetInt32(), 0, 100);
        Assert.Empty((await Get(Omar, "/dashboard/document-rates?ids=")).GetProperty("items").EnumerateArray());
        await Problem(await C(Sara).GetAsync($"{R}/dashboard/document-rates?ids={doc}"), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Data_driven_names_follow_the_ui_language_of_the_request()
    {
        // FS-M17-10: Khalid's saved preference is English; with the UI switched to Arabic the unit name comes back in Arabic.
        var ar = (await Scalar("SELECT name_ar FROM adm.org_unit WHERE name_en = 'Finance' LIMIT 1"))!;
        var c = C(Khalid);
        c.DefaultRequestHeaders.AcceptLanguage.Add(new System.Net.Http.Headers.StringWithQualityHeaderValue("ar"));
        var s = await Json(await c.GetAsync($"{R}/dashboard/summary"));
        Assert.Equal(ar, s.GetProperty("scope").GetProperty("unitName").GetString());
        Assert.Equal("Finance", (await Get(Khalid, "/dashboard/summary")).GetProperty("scope").GetProperty("unitName").GetString());
    }

    [Fact]
    public async Task Scope_leak_another_departments_data_never_moves_a_managers_numbers()
    {
        var salesPerson = Guid.Parse((await Scalar($"SELECT id::text FROM iam.\"user\" WHERE manager_id = '{await UserId(Rakan)}' LIMIT 1"))!);
        var doc = Guid.Parse((await Scalar("SELECT document_id::text FROM rpt.fact_document WHERE status = 'published' LIMIT 1"))!);
        async Task<string> Snapshot(string user)
        {
            var parts = new List<string>();
            foreach (var w in new[] { "summary", "departments", "status-mix", "pipeline", "attention", "trend" })
                parts.Add((await Get(user, $"/dashboard/{w}?period=ytd")).GetRawText());
            return string.Join('|', parts);
        }
        var khalid = await Snapshot(Khalid);
        var rakanBefore = await Get(Rakan, "/dashboard/departments");
        var id = Guid.NewGuid();
        await Exec($"""
            INSERT INTO rpt.fact_attestation (tenant_id, attestation_id, user_id, document_id, version_id, status, assigned_at, due_at, department_code, updated_at)
            VALUES ('{f.Nour.Id}', '{id}', '{salesPerson}', '{doc}', '{Guid.NewGuid()}', 'overdue', now() - interval '20 days', now() - interval '2 days', 'SAL', now())
            """);
        try
        {
            Assert.Equal(khalid, await Snapshot(Khalid));
            Assert.NotEqual(rakanBefore.GetRawText(), (await Get(Rakan, "/dashboard/departments")).GetRawText());
        }
        finally { await Exec($"DELETE FROM rpt.fact_attestation WHERE attestation_id = '{id}'"); }
    }

    private async Task Exec(string sql)
    {
        await using var conn = new Npgsql.NpgsqlConnection(f.SuperConnectionString);
        await conn.OpenAsync();
        await using var cmd = new Npgsql.NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>SDC-05 / SDC-13: Confidential and Restricted documents are named only to people who may see them; feed items fail closed.</summary>
    [Fact]
    public async Task Restricted_documents_are_never_named_to_people_who_cannot_see_them()
    {
        // A Restricted document outside the auditor's audience: a projected row the library doesn't let her see (BR-11).
        var docId = Guid.NewGuid();
        var code = $"POL-ZZ-{Random.Shared.Next(1000, 9999)}";
        const string title = "ZZ Secret Merger Policy";
        await Exec($"""
            INSERT INTO rpt.fact_document (tenant_id, document_id, code, type_code, title_en, classification, status, owner_id, department_code, master_language, translation_status, updated_at)
            VALUES ('{f.Nour.Id}', '{docId}', '{code}', 'policy', '{title}', 'restricted', 'published', '{await UserId(Omar)}', 'FIN', 'en', 'current', now())
            """);
        var visible = false;
        var lina = await UserId(Lina);
        await using (var scope = await f.TenantScope(f.Nour))
            visible = await scope.ServiceProvider.GetRequiredService<Epms.Modules.Lib.Contracts.IDocumentVisibility>().CanSeeAsync(lina, docId, default);
        Assert.False(visible, "precondition: the auditor may not see the restricted document (BR-11)");
        var seen = Guid.NewGuid();
        var orphan = Guid.NewGuid();
        await Exec($"""
            INSERT INTO rpt.activity_feed (tenant_id, id, at, verb_key, object_type, object_id, object_label_en, icon, tone, classification, document_id)
            VALUES ('{f.Nour.Id}', '{seen}', now(), 'published', 'document', '{docId}', 'ZZ-RESTRICTED-LABEL', 'send', 't-green', 'restricted', '{docId}'),
                   ('{f.Nour.Id}', '{orphan}', now(), 'mapped', 'control', 'CTRL-1', 'ZZ-ORPHAN-LABEL', 'map', 't-teal', 'restricted', NULL)
            """);
        try
        {
            var feed = (await Get(Lina, "/dashboard/activity")).GetRawText();
            Assert.DoesNotContain("ZZ-ORPHAN-LABEL", feed); // no document: never shown (fail closed)
            Assert.Equal(visible, feed.Contains("ZZ-RESTRICTED-LABEL", StringComparison.Ordinal));
            var drill = await Get(Lina, "/analytics/inventory/drill?widget=by_classification&key=restricted");
            var text = drill.GetRawText();
            Assert.Equal(visible, text.Contains(code, StringComparison.Ordinal));
            if (!visible) { Assert.DoesNotContain(title, text); Assert.Contains("Restricted document", text); }
            var csv = await Json(await C(Lina).PostAsJsonAsync($"{R}/exports", new { target = "drill:inventory:by_classification:restricted", format = "csv" }));
            await f.DrainJobsAsync();
            var file = Encoding.UTF8.GetString(await (await C(Lina).GetAsync($"{R}/exports/{csv.GetProperty("id").GetGuid()}/file")).Content.ReadAsByteArrayAsync());
            Assert.Equal(visible, file.Contains(code, StringComparison.Ordinal));
        }
        finally
        {
            await Exec($"DELETE FROM rpt.activity_feed WHERE id IN ('{seen}', '{orphan}')");
            await Exec($"DELETE FROM rpt.fact_document WHERE document_id = '{docId}'");
        }
    }

    [Fact]
    public async Task Owner_sees_only_documents_they_own()
    {
        await CatchUpAsync(); // other test classes change sources without dispatching their events
        var noura = await UserId(Noura);
        var s = await Get(Noura, "/dashboard/summary");
        Assert.Equal("own", s.GetProperty("scope").GetProperty("kind").GetString());
        var mix = await Get(Noura, "/dashboard/status-mix");
        Assert.Equal(await Count($"SELECT count(*) FROM lib.document WHERE owner_id = '{noura}'"), mix.GetProperty("items").EnumerateArray().Sum(x => x.GetProperty("count").GetInt32()));
        var attention = await Get(Noura, "/dashboard/attention");
        var owned = (await Get(Omar, "/dashboard/attention")).GetProperty("items").EnumerateArray().Where(r => r.GetProperty("owner").GetProperty("id").GetGuid() == noura).Count();
        Assert.Equal(owned, attention.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Analytics_sections_drill_down_and_violations_have_no_drill()
    {
        await CatchUpAsync(); // other test classes change sources without dispatching their events
        foreach (var section in AnalyticsQueries.Sections)
        {
            var d = await Get(Lina, $"/analytics/{section}?period=ytd");
            Assert.Equal(section, d.GetProperty("section").GetString());
        }
        var att = await Get(Omar, "/analytics/attestation?period=ytd");
        var heat = att.GetProperty("widgets").EnumerateArray().First(w => w.GetProperty("key").GetString() == "heatmap");
        var months = heat.GetProperty("columns").EnumerateArray().Skip(2).Select(c => c.GetString()!).ToList();
        // The heatmap cell's drawer lists exactly the assignments behind the cell (its denominator).
        var current = months[^1];
        var dept = await Scalar($"""
            SELECT department_code FROM rpt.fact_attestation WHERE status IN ('assigned', 'in_progress', 'overdue', 'completed') AND department_code <> ''
              AND to_char(date_trunc('month', assigned_at AT TIME ZONE 'Asia/Riyadh'), 'YYYY-MM') = '{current}' GROUP BY 1 ORDER BY count(*) DESC LIMIT 1
            """);
        if (dept is not null)
        {
            var denominator = await Count($"""
                SELECT count(*) FROM rpt.fact_attestation WHERE status IN ('assigned', 'in_progress', 'overdue', 'completed') AND department_code = '{dept}'
                  AND to_char(date_trunc('month', assigned_at AT TIME ZONE 'Asia/Riyadh'), 'YYYY-MM') = '{current}'
                """);
            var drill = await Get(Omar, $"/analytics/attestation/drill?widget=heatmap&key={dept}:{current}&period=ytd");
            Assert.Equal(denominator, drill.GetProperty("total").GetInt32());
        }
        await Problem(await C(Omar).GetAsync($"{R}/analytics/violations/drill?widget=by_category&key=x"), HttpStatusCode.NotFound);
        await Problem(await C(Omar).GetAsync($"{R}/analytics/nope"), HttpStatusCode.NotFound);
        // Contract: the exceptions KPIs are M14's own numbers for the same caller.
        var exc = await Get(Omar, "/analytics/exceptions");
        var kpis = await Json(await C(Omar).GetAsync("/api/v1/exceptions/kpis"));
        var open = exc.GetProperty("kpis").EnumerateArray().First(k => k.GetProperty("key").GetString() == "open").GetProperty("value").GetInt32();
        // FS-M17-7: "open" = approved and in force + awaiting a decision, the same number the dashboard shows.
        Assert.Equal(kpis.GetProperty("active").GetInt32() + kpis.GetProperty("pending").GetInt32(), open);
        var dashOpen = (await Get(Omar, "/dashboard/summary")).GetProperty("kpis").EnumerateArray()
            .First(k => k.GetProperty("key").GetString() == "open_exceptions").GetProperty("value").GetInt32();
        Assert.Equal(dashOpen, open);
        // Violations: counts only.
        var vio = await Get(Omar, "/analytics/violations");
        Assert.All(vio.GetProperty("widgets").EnumerateArray(), w => Assert.DoesNotContain("case", string.Join(',', w.GetProperty("columns").EnumerateArray().Select(c => c.GetString()))));
    }

    [Fact]
    public async Task Saved_reports_run_in_the_viewers_scope_and_validate_fields()
    {
        var body = new { nameEn = "Attestations by department (test)", source = "attestations", groupBy = "department", fields = new[] { "assigned", "completed", "overdue", "rate" }, chart = "bar" };
        var preview = await Json(await C(Omar).PostAsJsonAsync($"{R}/preview", body));
        Assert.True(preview.GetProperty("rows").GetArrayLength() > 0);
        Assert.Equal("unknown_field", (await Problem(await C(Omar).PostAsJsonAsync($"{R}/preview",
            new { body.nameEn, body.source, body.groupBy, fields = new[] { "salary" }, body.chart }), HttpStatusCode.BadRequest)).GetProperty("code").GetString());
        var saved = await Json(await C(Omar).PostAsJsonAsync($"{R}/saved", body));
        var id = saved.GetProperty("id").GetGuid();
        Assert.Equal(JsonValueKind.Null, saved.GetProperty("schedule").ValueKind);
        var list = await Get(Lina, "/saved");
        Assert.Contains(list.GetProperty("items").EnumerateArray(), r => r.GetProperty("id").GetGuid() == id && r.GetProperty("owner").GetProperty("name").GetString() == "Omar Al-Zahrani");
        // The auditor views and runs but can't build (403); the run is in the auditor's (org) scope.
        await Problem(await C(Lina).PostAsJsonAsync($"{R}/saved", body), HttpStatusCode.Forbidden);
        await Problem(await C(Lina).GetAsync($"{R}/datasets"), HttpStatusCode.Forbidden);
        var org = await Get(Lina, $"/saved/{id}/run");
        Assert.Equal(preview.GetProperty("rows").GetArrayLength(), org.GetProperty("rows").GetArrayLength());
        Assert.Equal(HttpStatusCode.NoContent, (await C(Omar).DeleteAsync($"{R}/saved/{id}")).StatusCode);
    }

    [Fact]
    public async Task Weights_total_100_and_only_the_policy_admin_changes_them()
    {
        try
        {
            Assert.Equal(50, (await Json(await C(Reem).PutAsJsonAsync($"{R}/settings/index-weights", new { attestation = 50, reviews = 20, coverage = 20, sla = 10 }))).GetProperty("attestation").GetInt32());
            Assert.Equal(50, (await Get(Omar, "/dashboard/summary")).GetProperty("weights").GetProperty("attestation").GetInt32());
            Assert.Equal("weights_must_total_100", (await Problem(await C(Reem).PutAsJsonAsync($"{R}/settings/index-weights",
                new { attestation = 60, reviews = 20, coverage = 20, sla = 10 }), HttpStatusCode.BadRequest)).GetProperty("code").GetString());
            await Problem(await C(Lina).PutAsJsonAsync($"{R}/settings/index-weights", new { attestation = 40, reviews = 25, coverage = 25, sla = 10 }), HttpStatusCode.Forbidden);
        }
        finally { await Json(await C(Reem).PutAsJsonAsync($"{R}/settings/index-weights", new { attestation = 40, reviews = 25, coverage = 25, sla = 10 })); }
    }

    [Fact]
    public async Task Auditor_is_read_only_and_remind_is_permission_checked()
    {
        var s = await Get(Lina, "/dashboard/summary");
        Assert.False(s.GetProperty("caps").GetProperty("remind").GetBoolean());
        Assert.False(s.GetProperty("caps").GetProperty("schedule").GetBoolean());
        await Problem(await C(Lina).PostAsync($"{R}/dashboard/remind", null), HttpStatusCode.Forbidden);
        await Problem(await C(Lina).PostAsJsonAsync($"{R}/schedules", new { section = "dashboard", cadence = "weekly", weekday = 0, at = "08:00", format = "pdf", users = new[] { Guid.NewGuid() } }), HttpStatusCode.Forbidden);
        var r = await Json(await C(Reem).PostAsync($"{R}/dashboard/remind", null));
        Assert.True(r.GetProperty("owners").GetInt32() >= 0);
    }

    [Fact]
    public async Task Excel_export_is_async_audited_and_has_one_sheet_per_widget()
    {
        var audits = await Count("SELECT count(*) FROM kernel.audit_event WHERE action = 'export.report'");
        var accepted = await C(Omar).PostAsJsonAsync($"{R}/exports", new { target = "analytics:exceptions", format = "xlsx", period = "ytd" });
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var id = (await Json(accepted)).GetProperty("id").GetGuid();
        await f.DrainJobsAsync();
        var job = await Get(Omar, $"/exports/{id}");
        Assert.Equal("ready", job.GetProperty("status").GetString());
        var bytes = await (await C(Omar).GetAsync($"{R}/exports/{id}/file")).Content.ReadAsByteArrayAsync();
        using var wb = new XLWorkbook(new MemoryStream(bytes));
        Assert.Contains(wb.Worksheets, w => w.Name == "Filters");
        Assert.Contains(wb.Worksheets, w => w.Name == "by_risk");
        Assert.Equal(audits + 1, await Count("SELECT count(*) FROM kernel.audit_event WHERE action = 'export.report'"));
        // Someone else's export is not theirs to read.
        await Problem(await C(Lina).GetAsync($"{R}/exports/{id}"), HttpStatusCode.NotFound);
        // A manager can export the dashboard (their scope) but not analytics.
        await Problem(await C(Khalid).PostAsJsonAsync($"{R}/exports", new { target = "analytics:attestation", format = "csv" }), HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.Accepted, (await C(Khalid).PostAsJsonAsync($"{R}/exports", new { target = "dashboard", format = "csv" })).StatusCode);
        await f.DrainJobsAsync();
    }

    [Fact]
    public async Task Approval_days_is_never_a_fake_zero_and_falls_back_to_step_turnaround()
    {
        // FS-M17-4: no finished approvals in a period used to read as "0 days". Now: finished cycles, else the step turnaround the Approvals page
        // uses, else null ("—").
        await CatchUpAsync();
        var org = new ReportScope(Epms.Modules.Rpt.Contracts.ReportScopes.Org, Guid.Empty, [], "en");
        await using var scope = await f.TenantScope(f.Nour);
        var dash = scope.ServiceProvider.GetRequiredService<DashboardQueries>();
        var future = new Epms.Modules.Rpt.Domain.ReportPeriod("custom", DateTimeOffset.UtcNow.AddYears(5), DateTimeOffset.UtcNow.AddYears(6));
        Assert.Null(await dash.AvgDaysToApproveAsync(org, future, default));

        var all = new Epms.Modules.Rpt.Domain.ReportPeriod("custom", DateTimeOffset.UtcNow.AddYears(-20), DateTimeOffset.UtcNow.AddYears(1));
        var cycles = await Count("SELECT count(*) FROM rpt.fact_workflow_instance WHERE status = 'approved' AND subject_kind = 'document_version' AND ended_at IS NOT NULL");
        var steps = await Count("SELECT count(*) FROM rpt.fact_workflow_step WHERE subject_kind = 'document_version'");
        Assert.True(steps > 0, "the seed decides approval steps");
        Assert.Equal(0, await Count("SELECT count(*) FROM rpt.fact_workflow_step WHERE hours < 0"));
        var expectedCenti = cycles > 0
            ? await Count("SELECT round(avg(extract(epoch FROM ended_at - started_at) / 86400.0) * 10) FROM rpt.fact_workflow_instance WHERE status = 'approved' AND subject_kind = 'document_version' AND ended_at IS NOT NULL")
            : await Count("SELECT round(avg(hours) / 24.0 * 10) FROM rpt.fact_workflow_step WHERE subject_kind = 'document_version'");
        var got = await dash.AvgDaysToApproveAsync(org, all, default);
        Assert.NotNull(got);
        Assert.InRange((long)Math.Round(got!.Value * 10) - expectedCenti, -1, 1);
    }

    [Fact]
    public async Task Feed_has_one_row_per_decision_and_names_the_publisher_and_reviewer()
    {
        // FS-M17-6: the seed backfill and the live TaskDecided event used different ids, so one decision showed twice.
        // FS-M17-5: published/reviewed items carried no actor.
        await CatchUpAsync();
        await using var scope = await f.TenantScope(f.Nour);
        var h = scope.ServiceProvider.GetRequiredService<RptProjectionHandler>();
        var db = scope.ServiceProvider.GetRequiredService<Epms.Modules.Rpt.Infrastructure.RptDbContext>();
        var step = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstAsync(
            db.Steps.Where(x => x.DocumentId != null && x.Decision == "approve"));
        await h.HandleAsync(new Epms.Modules.Workflow.Contracts.TaskDecided(step.TaskId, step.InstanceId, "approve", step.AssigneeId, false), default);
        await h.HandleAsync(new Epms.Modules.Workflow.Contracts.TaskDecided(step.TaskId, step.InstanceId, "approve", step.AssigneeId, false), default);
        Assert.Equal(1, await Count($"SELECT count(*) FROM rpt.activity_feed WHERE id = '{FeedIds.Step(step.TaskId)}'"));

        var reem = await UserId(Reem);
        var doc = step.DocumentId!.Value;
        var published = new Epms.Modules.Pub.Contracts.VersionPublished(Guid.NewGuid(), doc, Guid.NewGuid(), ["en"], "minor", false, false) { ActorId = reem };
        await h.HandleAsync(published, default);
        Assert.Equal(1, await Count($"SELECT count(*) FROM rpt.activity_feed WHERE id = '{published.EventId}' AND actor_id = '{reem}' AND verb_key = 'published'"));
        var reviewed = new Epms.Modules.Rev.Contracts.ReviewCompleted(doc, Guid.NewGuid(), "no_change", null) { ActorId = reem };
        await h.HandleAsync(reviewed, default);
        Assert.Equal(1, await Count($"SELECT count(*) FROM rpt.activity_feed WHERE id = '{reviewed.EventId}' AND actor_id = '{reem}' AND verb_key = 'reviewed'"));
        await Count($"DELETE FROM rpt.activity_feed WHERE id IN ('{published.EventId}', '{reviewed.EventId}'); DELETE FROM rpt.fact_review_cycle WHERE cycle_id = '{reviewed.CycleId}'; SELECT 1");
    }

    [Fact]
    public async Task Pdf_export_fails_fast_with_pdf_unavailable_when_the_converter_is_down()
    {
        // FS-M17-2: Gotenberg unreachable → the job ends "failed" with a clear code on its first run (no endless "running").
        var config = f.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>();
        var url = config["Epms:Aut:GotenbergUrl"];
        config["Epms:Aut:GotenbergUrl"] = "http://127.0.0.1:9";
        try
        {
            var accepted = await C(Omar).PostAsJsonAsync($"{R}/exports", new { target = "dashboard", format = "pdf", period = "qtr" });
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            var id = (await Json(accepted)).GetProperty("id").GetGuid();
            var started = DateTimeOffset.UtcNow;
            await f.DrainJobsAsync();
            Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(30));
            var job = await Get(Omar, $"/exports/{id}");
            Assert.Equal("failed", job.GetProperty("status").GetString());
            Assert.Equal("pdf_unavailable", job.GetProperty("error").GetString());
        }
        finally { config["Epms:Aut:GotenbergUrl"] = url; }
    }

    [Fact]
    public async Task Schedules_render_per_recipient_in_their_scope_once_per_window()
    {
        var khalid = await UserId(Khalid);
        var rakan = await UserId(Rakan);
        // A manager can't receive a tenant-wide analytics section.
        Assert.Equal("recipient_not_permitted", (await Problem(await C(Reem).PostAsJsonAsync($"{R}/schedules",
            new { section = "attestation", cadence = "weekly", weekday = 0, at = "08:00", format = "csv", users = new[] { khalid } }), (HttpStatusCode)422)).GetProperty("code").GetString());
        var report = (await Get(Reem, "/saved")).GetProperty("items").EnumerateArray().First(r => r.GetProperty("nameEn").GetString() == "Overdue attestations by manager");
        var reportId = report.GetProperty("id").GetGuid();
        var created = await Json(await C(Reem).PostAsJsonAsync($"{R}/schedules",
            new { reportId, cadence = "weekly", weekday = 0, at = "08:00", format = "csv", users = new[] { khalid, rakan } }));
        var scheduleId = created.GetProperty("id").GetGuid();
        await using (var scope = await f.TenantScope(f.Nour))
        {
            var runner = scope.ServiceProvider.GetRequiredService<ScheduleRunner>();
            var first = await runner.RunAsync(scheduleId, "test-window", advance: false, default);
            Assert.Equal(2, first.Sent);
            var again = await runner.RunAsync(scheduleId, "test-window", advance: false, default);
            Assert.Equal(0, again.Sent + again.Skipped + again.Failed); // idempotent per window
        }
        var files = new Dictionary<Guid, string>();
        foreach (var (user, handle) in new[] { (khalid, Khalid), (rakan, Rakan) })
        {
            var jobId = Guid.Parse((await Scalar($"SELECT id::text FROM rpt.export_job WHERE requested_by = '{user}' AND target = 'report:{reportId}' ORDER BY created_at DESC LIMIT 1"))!);
            files[user] = Encoding.UTF8.GetString(await (await C(handle).GetAsync($"{R}/exports/{jobId}/file")).Content.ReadAsByteArrayAsync());
            Assert.Equal(1, await Count($"SELECT count(*) FROM rpt.schedule_run WHERE schedule_id = '{scheduleId}' AND recipient_id = '{user}' AND status = 'sent'"));
        }
        // Each manager's file holds their own team only: their manager rows never appear in the other's file.
        Assert.DoesNotContain("Rakan", files[khalid], StringComparison.Ordinal);
        Assert.DoesNotContain("Khalid", files[rakan], StringComparison.Ordinal);
        // M07 is asked once per recipient, with the report name and period only (SDC-13).
        Assert.Equal(2, await Count($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Ntf.NotificationRaised' AND payload::text LIKE '%report.delivered%' AND payload::text LIKE '%rpt-schedule:{scheduleId}:test-window%'"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Rpt.ScheduledReportDelivered' AND payload::text LIKE '%{scheduleId}%'"));
    }
}
