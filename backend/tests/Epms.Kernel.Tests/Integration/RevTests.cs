using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Epms.Kernel.Events;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Rev.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M13 integration on the Nour seed: list scope (SDC-05) and KPI totals, the permission matrix (allowed and denied), outcomes (No change,
/// Minor/Major drafts completed by the publish event, Retire with undo and BR-24), idempotency, the sweep (send once, crash-safe, tenant time
/// zone gating), escalation, leaver transfer with a failed case and the watchdog, retention (archive, purge, legal hold, other schemas untouched).
/// </summary>
[Collection("epms")]
public sealed class RevTests(EpmsFixture f)
{
    private const string Sara = "u01", Khalid = "u02", Noura = "u03", Faisal = "u04", Reem = "u05", Omar = "u06", Lina = "u07", Admin = "u09",
        Turki = "u12", Saad = "u19", External = "x07";
    private const string Rev = "/api/v1/reviews";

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

    private Task<long> Count(string sql) => f.ScalarAsync(sql, f.Nour.Id, f.AppConnectionString);
    private Task<long> Super(string sql) => f.ScalarAsync(sql);

    private async Task<Guid> UserIdAsync(string user) => (await C(user).GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetGuid();

    private async Task<Guid> DocIdAsync(string code) =>
        (await Json(await C(Reem).GetAsync($"/api/v1/lib/documents/{code}"))).GetProperty("document").GetProperty("id").GetGuid();

    private static List<JsonElement> Items(JsonElement e) => [.. e.GetProperty("items").EnumerateArray()];

    private async Task<JsonElement?> RowAsync(string code)
    {
        var all = Items(await Json(await C(Reem).GetAsync($"{Rev}?due_within=100000&limit=1000")));
        return all.FirstOrDefault(i => i.GetProperty("code").GetString() == code) is { ValueKind: JsonValueKind.Object } row ? row : null;
    }

    private async Task<Guid> CycleAsync(string code) => (await RowAsync(code))!.Value.GetProperty("cycleId").GetGuid();

    private static HttpRequestMessage Outcome(Guid cycle, object body, string? key = null)
    {
        var m = new HttpRequestMessage(HttpMethod.Post, $"{Rev}/cycles/{cycle}/outcome") { Content = JsonContent.Create(body) };
        m.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString("N"));
        return m;
    }

    private async Task DispatchAsync()
    {
        var dispatcher = ActivatorUtilities.CreateInstance<OutboxDispatcher>(f.Services);
        for (var i = 0; i < 4; i++)
        {
            while (await dispatcher.DispatchTenantAsync(f.Nour.Id, default) > 0) { }
            await f.DrainJobsAsync();
        }
    }

    private async Task<T> InTenant<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = await f.TenantScope(f.Nour);
        return await work(scope.ServiceProvider);
    }

    /// <summary>Retire outcomes over 500 attesting people need the typed count (BR-24, SDC-20).</summary>
    private async Task<JsonElement> RetireAsync(string user, Guid cycle, string notes)
    {
        var r = await C(user).SendAsync(Outcome(cycle, new { outcome = "retire", notes }));
        if (r.StatusCode != (HttpStatusCode)422) return await Json(r);
        var p = await Problem(r, (HttpStatusCode)422);
        Assert.Equal("mass_confirmation_required", p.GetProperty("code").GetString());
        var count = int.Parse(p.GetProperty("errors").GetProperty("count")[0].GetString()!, CultureInfo.InvariantCulture);
        return await Json(await C(user).SendAsync(Outcome(cycle, new { outcome = "retire", notes, massConfirm = count })));
    }

    // ── list, scope and KPIs ──

    [Fact]
    public async Task List_is_scoped_on_the_server_and_kpis_match_the_list()
    {
        var kpis = await Json(await C(Reem).GetAsync($"{Rev}/kpis"));
        var list = await Json(await C(Reem).GetAsync($"{Rev}?due_within=90&limit=1000"));
        var days = Items(list).Select(i => i.GetProperty("daysLeft").GetInt32()).ToList();
        Assert.Equal(kpis.GetProperty("overdue").GetInt32(), days.Count(d => d < 0));
        Assert.Equal(kpis.GetProperty("due90").GetInt32(), days.Count(d => d >= 0));
        Assert.Equal(kpis.GetProperty("due30").GetInt32(), days.Count(d => d is >= 0 and <= 30));
        var overdue = await Json(await C(Reem).GetAsync($"{Rev}?overdue=true"));
        Assert.Equal(kpis.GetProperty("overdue").GetInt32(), overdue.GetProperty("total").GetInt32());
        Assert.True(list.GetProperty("canRemind").GetBoolean());
        // Overdue first, then by date.
        Assert.Equal(days.OrderBy(d => d < 0 ? 0 : 1).ThenBy(d => d), days);
        // The calendar adds up to the same rows, and a day filters the list to that date.
        var cal = Items(await Json(await C(Reem).GetAsync($"{Rev}/calendar?from=2000-01-01&to=2100-01-01")));
        var everything = await Json(await C(Reem).GetAsync($"{Rev}?due_within=100000&limit=1000"));
        Assert.Equal(everything.GetProperty("total").GetInt32(), cal.Sum(d => d.GetProperty("count").GetInt32()));
        var day = cal.First(d => d.GetProperty("count").GetInt32() > 0);
        var onDay = await Json(await C(Reem).GetAsync($"{Rev}?date={day.GetProperty("date").GetString()}"));
        Assert.Equal(day.GetProperty("count").GetInt32(), onDay.GetProperty("total").GetInt32());

        // Noura (review.view own docs) sees only her documents, even when she asks for someone else's.
        var noura = await UserIdAsync(Noura);
        var saad = await UserIdAsync(Saad);
        var mine = Items(await Json(await C(Noura).GetAsync($"{Rev}?due_within=100000&owner={saad}")));
        Assert.NotEmpty(mine);
        Assert.All(mine, i => Assert.Equal(noura, i.GetProperty("owner").GetProperty("id").GetGuid()));
        Assert.False((await Json(await C(Noura).GetAsync(Rev))).GetProperty("canRemind").GetBoolean());
        // Sara owns nothing and holds no review permission: nothing to see.
        Assert.Equal(0, (await Json(await C(Sara).GetAsync($"{Rev}?due_within=100000"))).GetProperty("total").GetInt32());
        Assert.Equal(0, (await Json(await C(Sara).GetAsync($"{Rev}/kpis"))).GetProperty("overdue").GetInt32());
        // The auditor reads everything but can't remind.
        var lina = await Json(await C(Lina).GetAsync($"{Rev}?due_within=100000&limit=1000"));
        Assert.Equal(everything.GetProperty("total").GetInt32(), lina.GetProperty("total").GetInt32());
        Assert.False(lina.GetProperty("canRemind").GetBoolean());
        // Seeded history and the tenant's offsets.
        Assert.True(kpis.GetProperty("onTimeCount").GetInt32() > 0);
        Assert.Equal([90, 60, 30], kpis.GetProperty("offsets").EnumerateArray().Select(x => x.GetInt32()));
    }

    // ── permission matrix ──

    [Fact]
    public async Task Permission_matrix_allows_and_denies_each_action()
    {
        var cycle = await CycleAsync("POL-IS-0001");
        // Remind: only review.remind (Policy Admin).
        foreach (var u in new[] { Omar, Noura, Faisal, Khalid, Sara, Lina, External, Admin })
            await Problem(await C(u).PostAsJsonAsync($"{Rev}/remind", new { cycleIds = new[] { cycle } }), HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.Accepted, (await C(Reem).PostAsJsonAsync($"{Rev}/remind", new { cycleIds = new[] { cycle } })).StatusCode);

        // Legal hold: only retention.legal_hold (Compliance).
        var hold = new { nameEn = "Matrix test hold", scopeType = "document", scopeRef = "POL-IS-0001", reason = "Permission matrix test hold." };
        foreach (var u in new[] { Reem, Noura, Faisal, Khalid, Sara, Lina, External, Admin })
            await Problem(await C(u).PostAsJsonAsync($"{Rev}/legal-holds", hold), HttpStatusCode.Forbidden);
        var placed = await Json(await C(Omar).PostAsJsonAsync($"{Rev}/legal-holds", hold));
        var holdId = placed.GetProperty("id").GetGuid();
        await Problem(await C(Omar).PostAsJsonAsync($"{Rev}/legal-holds/{holdId}/release", new { reason = "short" }), HttpStatusCode.BadRequest);
        var released = await Json(await C(Omar).PostAsJsonAsync($"{Rev}/legal-holds/{holdId}/release", new { reason = "Matrix test finished." }));
        Assert.False(released.GetProperty("active").GetBoolean());
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'legal_hold.placed' AND object_id = '{holdId}'"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'legal_hold.released' AND object_id = '{holdId}'"));
        // Reading holds and the retention log: compliance and auditors; not employees or authors.
        await Json(await C(Lina).GetAsync($"{Rev}/legal-holds"));
        await Problem(await C(Sara).GetAsync($"{Rev}/legal-holds"), HttpStatusCode.Forbidden);
        await Problem(await C(Noura).GetAsync($"{Rev}/retention/actions"), HttpStatusCode.Forbidden);

        // Frequency override: Policy Admin anywhere; an owner only where the type allows it (policies don't); others never.
        var doc = await DocIdAsync("POL-IS-0001"); // owned by Noura
        foreach (var u in new[] { Lina, Omar })
            await Problem(await C(u).PutAsJsonAsync($"{Rev}/documents/{doc}/schedule", new { frequencyMonths = 24, reason = "x" }), HttpStatusCode.Forbidden);
        // Without any review scope the document doesn't exist for them (no leak).
        foreach (var u in new[] { Sara, Khalid, External })
            await Problem(await C(u).PutAsJsonAsync($"{Rev}/documents/{doc}/schedule", new { frequencyMonths = 24, reason = "x" }), HttpStatusCode.NotFound);
        var p = await Problem(await C(Noura).PutAsJsonAsync($"{Rev}/documents/{doc}/schedule", new { frequencyMonths = 24, reason = "More stable now." }), HttpStatusCode.Forbidden);
        Assert.Equal("review_override_not_allowed", p.GetProperty("code").GetString());
        await Problem(await C(Reem).PutAsJsonAsync($"{Rev}/documents/{doc}/schedule", new { frequencyMonths = 24 }), HttpStatusCode.BadRequest);
        var changed = await Json(await C(Reem).PutAsJsonAsync($"{Rev}/documents/{doc}/schedule", new { frequencyMonths = 24, reason = "Stable content." }));
        Assert.Equal("override", changed.GetProperty("frequencySource").GetString());
        var anchor = DateOnly.Parse(changed.GetProperty("anchorDate").GetString()!, CultureInfo.InvariantCulture);
        Assert.Equal(anchor.AddMonths(24).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), changed.GetProperty("nextReviewDate").GetString());
        Assert.True(await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'review.schedule_changed' AND object_id = 'POL-IS-0001'") >= 1);
        // Back to the type default (12 months).
        var back = await Json(await C(Reem).PutAsJsonAsync($"{Rev}/documents/{doc}/schedule", new { frequencyMonths = 12, reason = "Back to the default." }));
        Assert.Equal("type_default", back.GetProperty("frequencySource").GetString());

        // Record an outcome: the owner or review.record_any; nobody else, even with read-all.
        var other = await CycleAsync("POL-FN-0009"); // owned by Khalid
        var otherDoc = await DocIdAsync("POL-FN-0009");
        Assert.False((await Json(await C(Lina).GetAsync($"{Rev}/documents/{otherDoc}"))).GetProperty("canRecord").GetBoolean());
        foreach (var u in new[] { Omar, Lina, Noura, Faisal, Sara, Admin })
            await Problem(await C(u).SendAsync(Outcome(other, new { outcome = "no_change" })), HttpStatusCode.Forbidden);
        await Problem(await C(Sara).GetAsync($"{Rev}/documents/{otherDoc}"), HttpStatusCode.NotFound);
    }

    // ── outcomes ──

    [Fact]
    public async Task No_change_by_the_owner_resets_the_date_once_per_key()
    {
        var cycle = await CycleAsync("PRC-IS-0007");
        var doc = await DocIdAsync("PRC-IS-0007");
        // No key → 400; Retire without notes → a field error.
        var noKey = new HttpRequestMessage(HttpMethod.Post, $"{Rev}/cycles/{cycle}/outcome") { Content = JsonContent.Create(new { outcome = "no_change" }) };
        await Problem(await C(Saad).SendAsync(noKey), HttpStatusCode.BadRequest);
        var bad = await Problem(await f.Client(user: Saad, lang: "ar").SendAsync(Outcome(cycle, new { outcome = "retire" })), HttpStatusCode.BadRequest);
        Assert.Equal("review_notes_required", bad.GetProperty("errors").GetProperty("notes")[0].GetString());

        var key = Guid.NewGuid().ToString("N");
        var first = await Json(await C(Saad).SendAsync(Outcome(cycle, new { outcome = "no_change", notes = "Still accurate." }, key)));
        var again = await Json(await C(Saad).SendAsync(Outcome(cycle, new { outcome = "no_change", notes = "Still accurate." }, key)));
        Assert.Equal(first.GetProperty("nextReviewDate").GetString(), again.GetProperty("nextReviewDate").GetString());
        Assert.Equal("completed", first.GetProperty("cycle").GetProperty("status").GetString());
        var p = await Problem(await C(Saad).SendAsync(Outcome(cycle, new { outcome = "no_change" })), HttpStatusCode.Conflict);
        Assert.Equal("cycle_already_completed", p.GetProperty("code").GetString());
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'review.outcome_recorded' AND after::text LIKE '%{cycle}%'"));

        var detail = await Json(await C(Saad).GetAsync($"{Rev}/documents/{doc}"));
        var months = detail.GetProperty("schedule").GetProperty("frequencyMonths").GetInt32();
        var anchor = DateOnly.Parse(detail.GetProperty("schedule").GetProperty("anchorDate").GetString()!, CultureInfo.InvariantCulture);
        Assert.Equal(anchor.AddMonths(months).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), first.GetProperty("nextReviewDate").GetString());
        Assert.Contains(detail.GetProperty("history").EnumerateArray(), h => h.GetProperty("id").GetGuid() == cycle && h.GetProperty("outcome").GetString() == "no_change");
        // Mirrored on the document (the M03 list column).
        var lib = await Json(await C(Reem).GetAsync("/api/v1/lib/documents/PRC-IS-0007"));
        Assert.Equal(first.GetProperty("nextReviewDate").GetString(), lib.GetProperty("document").GetProperty("nextReviewDate").GetString());
        // A completed outcome can't be rewritten, even with the database credentials (SDC-04).
        await Assert.ThrowsAnyAsync<Exception>(() => Count($"UPDATE rev.review_cycle SET outcome = 'retire' WHERE id = '{cycle}' RETURNING 1"));
    }

    [Fact]
    public async Task Minor_and_major_open_drafts_and_the_publish_completes_the_cycle()
    {
        var minorCycle = await CycleAsync("POL-HR-0003");
        var minor = await Json(await C(Reem).SendAsync(Outcome(minorCycle, new { outcome = "minor" })));
        var draft = minor.GetProperty("revisionVersionId").GetGuid();
        Assert.Equal("minor", minor.GetProperty("cycle").GetProperty("pendingOutcome").GetString());
        Assert.Equal(1, await Super($"SELECT count(*) FROM ver.document_version WHERE id = '{draft}' AND status = 'draft' AND change_class = 'minor'"));
        // A second outcome while one is in progress is refused.
        await Problem(await C(Reem).SendAsync(Outcome(minorCycle, new { outcome = "no_change" })), HttpStatusCode.Conflict);

        var majorCycle = await CycleAsync("POL-FN-0005");
        var major = await Json(await C(Reem).SendAsync(Outcome(majorCycle, new { outcome = "major" })));
        Assert.Equal(1, await Super($"SELECT count(*) FROM ver.document_version WHERE id = '{major.GetProperty("revisionVersionId").GetGuid()}' AND change_class = 'major'"));

        // M09 publishes the draft (its event): the cycle completes as Minor and the date re-anchors.
        var doc = await DocIdAsync("POL-HR-0003");
        await InTenant(async sp =>
        {
            await sp.GetRequiredService<LifecycleEvents>().OnPublishedAsync(new VersionPublished(Guid.NewGuid(), doc, draft, ["en"], "minor", false, false), default);
            return 0;
        });
        var detail = await Json(await C(Reem).GetAsync($"{Rev}/documents/{doc}"));
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("openCycle").ValueKind);
        Assert.Contains(detail.GetProperty("history").EnumerateArray(), h => h.GetProperty("id").GetGuid() == minorCycle && h.GetProperty("outcome").GetString() == "minor");
    }

    [Fact]
    public async Task Retire_can_be_undone_and_completes_only_on_its_own_retired_event()
    {
        var cycle = await CycleAsync("POL-HR-0010");
        var doc = await DocIdAsync("POL-HR-0010");
        var retired = await RetireAsync(Turki, cycle, "Replaced by POL-HR-0020");
        Assert.Equal("retire", retired.GetProperty("cycle").GetProperty("pendingOutcome").GetString());
        Assert.True(retired.GetProperty("undoUntil").GetDateTimeOffset() > DateTimeOffset.UtcNow);

        // Undo within the window: back to waiting for an outcome, at its previous stage.
        var stage = retired.GetProperty("cycle").GetProperty("stage").GetString();
        var undone = await Json(await C(Turki).PostAsync($"{Rev}/cycles/{cycle}/undo-retire", null));
        Assert.Equal(JsonValueKind.Null, undone.GetProperty("pendingOutcome").ValueKind);
        Assert.Equal(stage, undone.GetProperty("stage").GetString());
        Assert.Equal(0, await Super($"SELECT count(*) FROM pub.retirement WHERE document_id = '{doc}' AND undone_at IS NULL AND retired_at IS NULL"));

        // Retire again; a different retirement's event cancels nothing it shouldn't, the matching one completes the cycle.
        var again = await RetireAsync(Turki, cycle, "Replaced by POL-HR-0020");
        var retirement = again.GetProperty("retirementId").GetGuid();
        await InTenant(async sp =>
        {
            var events = sp.GetRequiredService<LifecycleEvents>();
            await events.OnRetiredAsync(new DocumentRetired(doc, null, retirement, DateOnly.FromDateTime(DateTime.UtcNow), "Replaced"), default);
            return 0;
        });
        Assert.Equal(1, await Count($"SELECT count(*) FROM rev.review_cycle WHERE id = '{cycle}' AND status = 'completed' AND outcome = 'retire'"));
        // Leave the document published for other tests: the pending retirement never commits.
        await Super($"UPDATE pub.retirement SET undone_at = now() WHERE id = '{retirement}' AND retired_at IS NULL RETURNING 1");
    }

    [Fact]
    public async Task Remind_owners_sends_once_per_owner_per_day()
    {
        var a = await CycleAsync("POL-RK-0001");
        var b = await CycleAsync("POL-OP-0003"); // same owner (Sultan)
        var first = await Json(await C(Reem).PostAsJsonAsync($"{Rev}/remind", new { cycleIds = new[] { a, b } }));
        Assert.Equal(1, first.GetProperty("sent").GetInt32());
        Assert.Equal(1, first.GetProperty("alreadyReminded").GetInt32());
        var second = await Json(await C(Reem).PostAsJsonAsync($"{Rev}/remind", new { cycleIds = new[] { a } }));
        Assert.Equal(0, second.GetProperty("sent").GetInt32());
        Assert.Equal(1, second.GetProperty("alreadyReminded").GetInt32());
        await Problem(await C(Reem).PostAsJsonAsync($"{Rev}/remind", new { cycleIds = Enumerable.Range(0, 201).Select(_ => Guid.NewGuid()) }), HttpStatusCode.BadRequest);
        await DispatchAsync();
        var sultan = await UserIdAsync("u28");
        Assert.True(await Count($"SELECT count(*) FROM ntf.notification WHERE event_key IN ('review.due','review.overdue') AND user_id = '{sultan}'") >= 1);
    }

    // ── sweep ──

    [Fact]
    public async Task Sweep_sends_each_milestone_once_in_the_tenant_time_zone()
    {
        var doc = await DocIdAsync("GDL-HR-0002");
        var start = f.Clock.Offset;
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        void At(int h, int m) => f.Clock.Offset = new DateTimeOffset(day.ToDateTime(new TimeOnly(h, m)), TimeSpan.Zero) - DateTimeOffset.UtcNow;
        Task<SweepResult> Run() => InTenant(sp => sp.GetRequiredService<SweepService>().RunAsync(true, true, default));
        string Open(string extra = "") => $"SELECT count(*) FROM rev.review_cycle WHERE document_id = '{doc}' AND status = 'open' {extra}";
        try
        {
            // 04:30 UTC = 07:30 in Riyadh: the cycle opens today, but today's reminder waits for 08:00 local.
            await Super($"UPDATE rev.review_cycle SET status = 'cancelled' WHERE document_id = '{doc}' AND status = 'open' RETURNING 1");
            await Super($"UPDATE rev.review_schedule SET next_review_date = '{day.AddDays(90):yyyy-MM-dd}' WHERE document_id = '{doc}' RETURNING 1");
            At(4, 30);
            await Run();
            Assert.Equal(1, await Count(Open()));
            Assert.Equal(0, await Count($"SELECT count(*) FROM rev.reminder_log l JOIN rev.review_cycle c ON c.id = l.cycle_id WHERE c.document_id = '{doc}' AND c.status = 'open'"));
            At(5, 30);
            await Run();
            await Run(); // a rerun (or a restarted worker) sends nothing twice
            Assert.Equal(1, await Count($"SELECT count(*) FROM rev.reminder_log l JOIN rev.review_cycle c ON c.id = l.cycle_id WHERE c.document_id = '{doc}' AND c.status = 'open'"));
            Assert.Equal(1, await Count(Open("AND stage = 'd90'")));

            // 21:30 UTC is already tomorrow in Riyadh (00:30): a review due tomorrow + 90 opens its cycle, but nothing goes out before 08:00.
            await Super($"UPDATE rev.review_cycle SET status = 'cancelled' WHERE document_id = '{doc}' AND status = 'open' RETURNING 1");
            await Super($"UPDATE rev.review_schedule SET next_review_date = '{day.AddDays(91):yyyy-MM-dd}' WHERE document_id = '{doc}' RETURNING 1");
            At(21, 30);
            await Run();
            Assert.Equal(1, await Count(Open($"AND due_date = '{day.AddDays(91):yyyy-MM-dd}' AND stage = 'none'")));
        }
        finally { f.Clock.Offset = start; }
    }

    [Fact]
    public async Task Escalation_reaches_the_parent_head_once_when_the_owner_is_the_head()
    {
        // POL-LG-0006: owner Faisal heads Legal → the Executive Office head (Ibrahim).
        var cycle = await CycleAsync("POL-LG-0006");
        var r = await Json(await C(Reem).PostAsync($"{Rev}/dev/sweep?cycle={cycle}&days=30", null));
        Assert.True(r.GetProperty("escalations").GetInt32() >= 1);
        await Json(await C(Reem).PostAsync($"{Rev}/dev/sweep", null));
        var ibrahim = await UserIdAsync("u30");
        Assert.Equal(1, await Count($"SELECT count(*) FROM rev.reminder_log WHERE cycle_id = '{cycle}' AND kind = 'escalation' AND recipient_id = '{ibrahim}'"));
        var row = (await RowAsync("POL-LG-0006"))!.Value;
        Assert.True(row.GetProperty("escalated").GetBoolean());
        Assert.Equal("escalated", row.GetProperty("stage").GetString());
    }

    // ── ownership ──

    [Fact]
    public async Task A_leaver_s_documents_go_to_the_head_and_a_missing_head_alerts_until_resolved()
    {
        var dana = await UserIdAsync("u21");
        var omar = await UserIdAsync(Omar);
        var codes = new[] { "STD-PR-0002", "PRC-PR-0004", "POL-PR-0002" };
        // Make the chain headless (Compliance and the Executive Office are vacant), then deactivate Dana.
        const string Units = "('CMP','EXE')";
        await Super($"UPDATE adm.org_unit SET head_vacant = true WHERE code IN {Units} AND tenant_id = '{f.Nour.Id}' RETURNING 1");
        try
        {
            (await C(Admin).PatchAsJsonAsync($"/api/v1/iam/users/{dana}", new { status = "deactivated" })).EnsureSuccessStatusCode();
            await DispatchAsync();
            Assert.Equal(3, await Count($"SELECT count(*) FROM rev.ownership_transfer WHERE from_user = '{dana}' AND status = 'failed'"));
            var reem = await UserIdAsync(Reem);
            Assert.True(await Count($"SELECT count(*) FROM ntf.notification WHERE event_key = 'review.owner_unresolved' AND user_id = '{reem}'") >= 1);
        }
        finally
        {
            await Super($"UPDATE adm.org_unit SET head_vacant = false WHERE code IN {Units} AND tenant_id = '{f.Nour.Id}' RETURNING 1");
        }
        // The watchdog retries once a head exists: every document now belongs to the Compliance head, audited per document.
        var res = await Json(await C(Reem).PostAsync($"{Rev}/dev/watchdog", null));
        Assert.True(res.GetProperty("done").GetInt32() >= 3);
        foreach (var code in codes)
        {
            var d = await Json(await C(Reem).GetAsync($"/api/v1/lib/documents/{code}"));
            Assert.Equal(omar, d.GetProperty("document").GetProperty("owner").GetProperty("id").GetGuid());
        }
        Assert.Equal(3, await Count($"SELECT count(*) FROM rev.ownership_transfer WHERE from_user = '{dana}' AND status = 'done' AND to_user = '{omar}'"));
        Assert.True(await Count("SELECT count(*) FROM kernel.audit_event WHERE action = 'lib.document.owner_changed' AND after::text LIKE '%leaver%'") >= 3);
        await DispatchAsync();
        Assert.True(await Count($"SELECT count(*) FROM ntf.notification WHERE event_key = 'review.owner_assigned' AND user_id = '{omar}'") >= 3);
    }

    // ── retention ──

    [Fact]
    public async Task Retention_purges_old_versions_skips_held_ones_and_never_touches_other_records()
    {
        // Keep the shared seed stable for other tests: policies are not archived during this test.
        await Super("UPDATE rev.type_rule SET archive_after_months = 1200 WHERE type_code = 'POL' RETURNING 1");
        var hold = await Json(await C(Omar).PostAsJsonAsync($"{Rev}/legal-holds",
            new { nameEn = "Regulator inquiry", scopeType = "document_type", scopeRef = "POL", reason = "Preserve all policy records for the inquiry." }));
        try
        {
            var actionsBefore = await Super("SELECT count(*) FROM rev.retention_action");
            var dry = await Json(await C(Omar).PostAsync($"{Rev}/retention/run?dryRun=true", null));
            var actions = dry.GetProperty("actions").EnumerateArray().Select(a => (a.GetProperty("documentCode").GetString(), a.GetProperty("action").GetString())).ToList();
            Assert.Contains(("PRC-FN-0003", "purge"), actions);
            Assert.Contains(("POL-LG-0009", "skipped_hold"), actions);
            Assert.DoesNotContain(actions, a => a.Item1 == "POL-IT-0004");
            Assert.Equal(actionsBefore, await Super("SELECT count(*) FROM rev.retention_action")); // the dry run writes nothing
            await Problem(await C(Reem).PostAsync($"{Rev}/retention/run?dryRun=true", null), HttpStatusCode.Forbidden);

            var att = await Super("SELECT count(*) FROM att.attestation");
            var wf = await Super("SELECT count(*) FROM wf.instance");
            var audit = await Super("SELECT count(*) FROM kernel.audit_event");
            var run = await Json(await C(Omar).PostAsync($"{Rev}/retention/run?dryRun=false", null));
            Assert.Equal(dry.GetProperty("purged").GetInt32(), run.GetProperty("purged").GetInt32());
            Assert.Equal(att, await Super("SELECT count(*) FROM att.attestation"));
            Assert.Equal(wf, await Super("SELECT count(*) FROM wf.instance"));
            Assert.True(await Super("SELECT count(*) FROM kernel.audit_event") > audit); // audit only grows

            // The tombstone stays (row, label, hash); the content is gone. The held policy keeps its content.
            Assert.Equal(1, await Super("SELECT count(*) FROM ver.document_version v JOIN lib.document d ON d.id = v.document_id WHERE d.code = 'PRC-FN-0003' AND v.purged_at IS NOT NULL AND v.content_hash IS NOT NULL AND v.label = '1.0'"));
            Assert.Equal(0, await Super("SELECT count(*) FROM aut.content_variant c JOIN lib.document d ON d.id = c.document_id WHERE d.code = 'PRC-FN-0003'"));
            Assert.True(await Super("SELECT count(*) FROM aut.content_variant c JOIN lib.document d ON d.id = c.document_id WHERE d.code = 'POL-LG-0009'") > 0);
            var log = Items(await Json(await C(Lina).GetAsync($"{Rev}/retention/actions?document=POL-LG-0009")));
            Assert.Contains(log, a => a.GetProperty("action").GetString() == "skipped_hold");

            // Released → the next run purges the held policy; then nothing is left (idempotent).
            await Json(await C(Omar).PostAsJsonAsync($"{Rev}/legal-holds/{hold.GetProperty("id").GetGuid()}/release", new { reason = "Inquiry closed by the regulator." }));
            var next = await Json(await C(Omar).PostAsync($"{Rev}/retention/run?dryRun=false", null));
            Assert.Contains(next.GetProperty("actions").EnumerateArray(), a => a.GetProperty("documentCode").GetString() == "POL-LG-0009" && a.GetProperty("action").GetString() == "purge");
            var third = await Json(await C(Omar).PostAsync($"{Rev}/retention/run?dryRun=true", null));
            Assert.DoesNotContain(third.GetProperty("actions").EnumerateArray(), a => a.GetProperty("action").GetString() == "purge");
        }
        finally
        {
            await Super("UPDATE rev.type_rule SET archive_after_months = 24 WHERE type_code = 'POL' RETURNING 1");
        }
    }

    [Fact]
    public async Task Rev_tables_are_isolated_per_tenant()
    {
        Assert.True(await Super("SELECT count(*) FROM rev.review_schedule") > 0);
        Assert.Equal(0, await f.ScalarAsync("SELECT count(*) FROM rev.review_schedule", f.TestB.Id, f.AppConnectionString));
        Assert.Equal(0, await f.ScalarAsync("SELECT count(*) FROM rev.review_cycle", f.TestB.Id, f.AppConnectionString));
        Assert.Equal(0, (await Json(await f.Client("test-b", "u05").GetAsync($"{Rev}?due_within=100000"))).GetProperty("total").GetInt32());
    }
}
