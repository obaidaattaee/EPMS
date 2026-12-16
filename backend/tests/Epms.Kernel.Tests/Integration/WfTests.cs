using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M08 integration on the Nour seed: the seeded approvals, submit → approve end to end (audit, hash, version approved), the submission gate,
/// reject / return / request information, SoD at assignment, immutable decisions and template versions, idempotent decisions and SLA sweeps,
/// templates (validation and publish), delegation rules, admin reassignment, and RLS.
/// </summary>
[Collection("epms")]
public sealed class WfTests(EpmsFixture f)
{
    private const string Author = "u03", Faisal = "u04", Reem = "u05", Omar = "u06", Lina = "u07", Employee = "u01", Turki = "u12", Yousef = "u14",
        Nawaf = "u20", Ibrahim = "u30";
    private const string Wf = "/api/v1/wf";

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
        return JsonDocument.Parse(text).RootElement;
    }

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    private Task<long> Count(string sql) => f.ScalarAsync(sql, f.Nour.Id, f.AppConnectionString);

    private async Task<Guid> IdOfAsync(string emailPrefix)
    {
        await using var conn = new NpgsqlConnection(f.SuperConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"SELECT id FROM iam.\"user\" WHERE tenant_id = '{f.Nour.Id}' AND email LIKE '{emailPrefix}.%' LIMIT 1", conn);
        return (Guid)(await cmd.ExecuteScalarAsync())!;
    }

    private async Task<Guid> CategoryAsync(string key) =>
        (await C(Author).GetFromJsonAsync<JsonElement>("/api/v1/lib/catalog")).GetProperty("categories").EnumerateArray()
            .First(c => c.GetProperty("key").GetString() == key).GetProperty("id").GetGuid();

    /// <summary>A new policy draft by <paramref name="author"/> in <paramref name="department"/> with the required metadata.</summary>
    private async Task<(string Code, Guid DocumentId, Guid VersionId)> DraftAsync(string author, string department, string title, string risk = "medium",
        bool writeSections = true)
    {
        var created = await Json(await C(author).PostAsJsonAsync("/api/v1/aut/drafts", new
        {
            typeCode = "POL", start = "template",
            meta = new
            {
                titleEn = title, titleAr = "سياسة اختبار المسار", categoryId = await CategoryAsync("sec"), departmentCode = department, classification = "internal",
                masterLanguage = "en", custom = new Dictionary<string, string> { ["risk_rating"] = risk, ["regulatory_reference"] = "NCA ECC 2-1" },
            },
        }));
        var versionId = created.GetProperty("versionId").GetGuid();
        if (writeSections) await WriteSectionsAsync(author, versionId);
        return (created.GetProperty("code").GetString()!, created.GetProperty("documentId").GetGuid(), versionId);
    }

    /// <summary>Writes a sentence into the first clause of every template section (mandatory sections can't be empty at submit, AUT-03).</summary>
    private async Task WriteSectionsAsync(string author, Guid versionId)
    {
        var url = $"/api/v1/aut/versions/{versionId}/variants/en";
        var get = await C(author).GetAsync(url);
        var view = await Json(get);
        var content = JsonNode.Parse(view.GetProperty("variant").GetProperty("content").GetRawText())!.AsObject();
        foreach (var section in content["content"]!.AsArray().OfType<JsonObject>())
        {
            var clause = section["content"]!.AsArray().OfType<JsonObject>().FirstOrDefault(c => (string?)c["type"] == "clause");
            if (clause is not null) clause["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Written for the workflow tests." });
        }
        var req = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(new { content }) };
        req.Headers.TryAddWithoutValidation("If-Match", get.Headers.ETag!.Tag);
        await Json(await C(author).SendAsync(req));
    }

    private static object Submit(Guid versionId, string cls = "major", bool fastTrack = false, string? justification = null) => new
    {
        versionId, changeSummaryEn = "First issue of the policy.", changeSummaryAr = "الإصدار الأول من السياسة.", changeClass = cls,
        effectiveDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30)), fastTrack, justification,
    };

    private async Task<JsonElement> SubmitAsync(string author, Guid versionId) => await Json(await C(author).PostAsJsonAsync($"{Wf}/submissions", Submit(versionId)));

    /// <summary>The caller's open task on the instance.</summary>
    private async Task<JsonElement> OpenTaskAsync(string user, Guid instanceId)
    {
        var mine = await Json(await C(user).GetAsync($"{Wf}/tasks/mine"));
        return mine.GetProperty("items").EnumerateArray().Single(t => t.GetProperty("instanceId").GetGuid() == instanceId && t.GetProperty("mine").GetBoolean());
    }

    private async Task<JsonElement> DecideAsync(string user, Guid instanceId, string decision, string? comment = null)
    {
        var task = await OpenTaskAsync(user, instanceId);
        return await Json(await C(user).PostAsJsonAsync($"{Wf}/tasks/{task.GetProperty("taskId").GetGuid()}/decision", new { decision, comment }));
    }

    private async Task<string> VersionStatusAsync(Guid versionId) =>
        (await C(Omar).GetFromJsonAsync<JsonElement>($"/api/v1/ver/versions/{versionId}")).GetProperty("version").GetProperty("status").GetString()!;

    [Fact]
    public async Task Reviewers_with_an_open_task_comment_inline_on_the_locked_version()
    {
        // G-M04-2: Faisal holds WT-2291 (Legal review) on POL-IT-0012's version in review.
        const string Aut = "/api/v1/aut";
        var view = await Json(await C(Faisal).GetAsync($"{Aut}/editor/POL-IT-0012"));
        Assert.NotEqual("draft", view.GetProperty("version").GetProperty("status").GetString());
        Assert.False(view.GetProperty("canEdit").GetBoolean());
        Assert.True(view.GetProperty("canComment").GetBoolean());
        var variantId = view.GetProperty("variant").GetProperty("id").GetGuid();
        var clauseKey = view.GetProperty("clauses").EnumerateArray().First(c => !c.GetProperty("isHeading").GetBoolean()).GetProperty("stableKey").GetString();

        var thread = await Json(await C(Faisal).PostAsJsonAsync($"{Aut}/variants/{variantId}/threads", new { clauseKey, quote = "review", body = "Legal: please cite the regulation." }));
        try
        {
            // Compliance can read the version but holds no task on it: still locked. An employee can't see it at all.
            Assert.False((await Json(await C(Omar).GetAsync($"{Aut}/editor/POL-IT-0012"))).GetProperty("canComment").GetBoolean());
            Assert.Equal("version_locked", Code(await Problem(await C(Omar).PostAsJsonAsync($"{Aut}/variants/{variantId}/threads",
                new { clauseKey, quote = "x", body = "x" }), HttpStatusCode.Conflict)));
            await Problem(await C(Employee).PostAsJsonAsync($"{Aut}/variants/{variantId}/threads", new { clauseKey, quote = "x", body = "x" }), HttpStatusCode.NotFound);
            // The author sees the reviewer's thread.
            Assert.Contains((await Json(await C(Author).GetAsync($"{Aut}/variants/{variantId}/threads"))).EnumerateArray(),
                t => t.GetProperty("id").GetGuid() == thread.GetProperty("id").GetGuid());
            // Resolving: a reviewer resolves and reopens the threads they started, never anyone else's (the author's seeded thread here).
            var mine = thread.GetProperty("id").GetGuid();
            Assert.Equal("resolved", (await Json(await C(Faisal).PutAsJsonAsync($"{Aut}/threads/{mine}/resolved", new { resolved = true }))).GetProperty("status").GetString());
            Assert.Equal("open", (await Json(await C(Faisal).PutAsJsonAsync($"{Aut}/threads/{mine}/resolved", new { resolved = false }))).GetProperty("status").GetString());
            // A thread the author started (the version is locked for everyone's edits, so it is written directly).
            var author = (await C(Author).GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetGuid();
            var other = Guid.NewGuid();
            await f.ScalarAsync($"INSERT INTO aut.comment_thread (id, tenant_id, variant_id, clause_key, status, created_by, created_at) VALUES ('{other}', '{f.Nour.Id}', '{variantId}', '{clauseKey}', 'open', '{author}', now())");
            try
            {
                Assert.Equal("version_locked", Code(await Problem(await C(Faisal).PutAsJsonAsync($"{Aut}/threads/{other}/resolved", new { resolved = true }), HttpStatusCode.Conflict)));
                Assert.Equal(1, await Count($"SELECT count(*) FROM aut.comment_thread WHERE id = '{other}' AND status = 'open'"));
            }
            finally { await f.ScalarAsync($"DELETE FROM aut.comment_thread WHERE id = '{other}'"); }
        }
        finally
        {
            await C(Faisal).DeleteAsync($"{Aut}/comments/{thread.GetProperty("comments")[0].GetProperty("id").GetGuid()}");
        }
    }

    [Fact]
    public async Task Seeded_approvals_show_in_the_approvers_inbox_and_stay_hidden_from_others()
    {
        var mine = await Json(await C(Faisal).GetAsync($"{Wf}/tasks/mine"));
        var codes = mine.GetProperty("items").EnumerateArray().Where(t => t.GetProperty("mine").GetBoolean()).Select(t => t.GetProperty("code").GetString()).ToList();
        Assert.Contains("WT-2291", codes);
        Assert.Contains("WT-2288", codes);
        Assert.True(mine.GetProperty("kpis").GetProperty("overdue").GetInt32() >= 1);
        Assert.True((await Json(await C(Faisal).GetAsync($"{Wf}/tasks/mine/count"))).GetProperty("count").GetInt32() >= 2);

        var task = await Json(await C(Faisal).GetAsync($"{Wf}/tasks/WT-2291"));
        Assert.True(task.GetProperty("canDecide").GetBoolean());
        Assert.Equal("Legal review", task.GetProperty("stepNameEn").GetString());
        Assert.Equal(2, task.GetProperty("stepNo").GetInt32());
        Assert.Equal("POL-IT-0012", task.GetProperty("subject").GetProperty("displayId").GetString());
        Assert.Equal(["c3-5", "c3-6"], task.GetProperty("comments").EnumerateArray().Select(c => c.GetProperty("clauseKey").GetString()).ToList());
        Assert.Equal("approve", task.GetProperty("steps")[0].GetProperty("units")[0].GetProperty("tasks")[0].GetProperty("decision").GetString());

        // Compliance (wf.review_approve "all") sees it read-only; the author can follow it; an employee gets 404.
        var omar = await Json(await C(Omar).GetAsync($"{Wf}/tasks/WT-2291"));
        Assert.False(omar.GetProperty("canDecide").GetBoolean());
        var asAuthor = await Json(await C(Author).GetAsync($"{Wf}/tasks/WT-2291"));
        Assert.True(asAuthor.GetProperty("isAuthor").GetBoolean());
        // Following someone else's task is read-only, not "blocked by SoD" (that is only for an assignee's own open task).
        Assert.False(asAuthor.GetProperty("sodBlocked").GetBoolean());
        Assert.True(asAuthor.GetProperty("readOnly").GetBoolean());
        await Problem(await C(Employee).GetAsync($"{Wf}/tasks/WT-2291"), HttpStatusCode.NotFound);
        await Problem(await C(Lina).PostAsJsonAsync($"{Wf}/tasks/{task.GetProperty("taskId").GetGuid()}/decision", new { decision = "approve" }), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Submit_then_every_step_approves_and_the_version_is_approved_with_an_immutable_trail()
    {
        var (code, _, versionId) = await DraftAsync(Author, "OPS", "Workflow Happy Path Policy");
        var preview = await Json(await C(Author).GetAsync($"{Wf}/submissions/preview?versionId={versionId}&changeClass=major"));
        Assert.Equal("Policy — major change", preview.GetProperty("templateNameEn").GetString());

        var started = await SubmitAsync(Author, versionId);
        var instanceId = started.GetProperty("instanceId").GetGuid();
        Assert.Equal("in_review", await VersionStatusAsync(versionId));
        await Problem(await C(Author).PostAsJsonAsync($"{Wf}/submissions", Submit(versionId)), HttpStatusCode.Conflict);

        // The first assignee joins the document's reviewers, so the "assigned" draft scope lets him open it (and his notice is not redacted).
        Assert.Equal(1, await Count($"SELECT count(*) FROM lib.document WHERE code = '{code}' AND '{await IdOfAsync("nawaf")}'::uuid = ANY(reviewer_ids)"));
        Assert.Equal(HttpStatusCode.OK, (await C(Nawaf).GetAsync($"/api/v1/lib/documents/{code}")).StatusCode);

        // Unit head (OPS → Nawaf), Legal (Faisal), Compliance (Omar) and Security (Faisal or Yousef) in parallel, then Executive (Ibrahim).
        await DecideAsync(Nawaf, instanceId, "approve");
        var legal = await OpenTaskAsync(Faisal, instanceId);
        await DecideAsync(Faisal, instanceId, "approve", "Fine from a legal view.");
        // Same decision again on the same task: refused, nothing changes (no double counting).
        await Problem(await C(Faisal).PostAsJsonAsync($"{Wf}/tasks/{legal.GetProperty("taskId").GetGuid()}/decision", new { decision = "approve" }), HttpStatusCode.Conflict);
        await DecideAsync(Omar, instanceId, "approve");
        await DecideAsync(Yousef, instanceId, "approve");
        Assert.Equal("running", (await Json(await C(Ibrahim).GetAsync($"{Wf}/tasks/{(await OpenTaskAsync(Ibrahim, instanceId)).GetProperty("code").GetString()}"))).GetProperty("instanceStatus").GetString());
        var last = await DecideAsync(Ibrahim, instanceId, "approve");
        Assert.Equal("approved", last.GetProperty("instanceStatus").GetString());
        Assert.Equal("approved", await VersionStatusAsync(versionId));

        // Faisal's parallel security task was closed when Yousef approved the security branch (any of the group).
        Assert.Equal(1, await Count($"SELECT count(*) FROM wf.task WHERE instance_id = '{instanceId}' AND status = 'skipped' AND end_reason = 'unit_complete'"));
        Assert.Equal(5, await Count($"SELECT count(*) FROM wf.task WHERE instance_id = '{instanceId}' AND decision = 'approve' AND version_hash IS NOT NULL"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'wf.instance.started' AND object_id = '{instanceId}'"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'wf.instance.approved' AND object_id = '{instanceId}'"));
        Assert.Equal(5, await Count($"SELECT count(*) FROM kernel.audit_event e JOIN wf.task t ON e.object_id = 'WT-' || t.number WHERE e.action = 'wf.task.decided' AND t.instance_id = '{instanceId}'"));

        // Decided tasks can't be changed or removed, even by the application role.
        await using var conn = new NpgsqlConnection(f.AppConnectionString);
        await conn.OpenAsync();
        await using (var set = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{f.Nour.Id}', false)", conn)) await set.ExecuteNonQueryAsync();
        await using (var upd = new NpgsqlCommand($"UPDATE wf.task SET comment = 'changed' WHERE instance_id = '{instanceId}' AND decision IS NOT NULL", conn))
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => upd.ExecuteNonQueryAsync())).SqlState);
        await using (var del = new NpgsqlCommand($"DELETE FROM wf.task WHERE instance_id = '{instanceId}' AND decision IS NOT NULL", conn))
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => del.ExecuteNonQueryAsync())).SqlState);
        await using (var tv = new NpgsqlCommand("UPDATE wf.template_version SET name_en = 'x'", conn))
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => tv.ExecuteNonQueryAsync())).SqlState);
        Assert.StartsWith("POL-", code, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_submission_gate_lists_every_blocker_and_checks_fast_track_justification()
    {
        var (_, documentId, versionId) = await DraftAsync(Author, "OPS", "Workflow Gate Policy");
        var r = await C(Author).PostAsJsonAsync($"{Wf}/submissions", new { versionId, changeClass = (string?)null, effectiveDate = (DateOnly?)null });
        var problem = await Problem(r, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("submission_blocked", Code(problem));
        var blockers = problem.GetProperty("errors").GetProperty("blockers").EnumerateArray().Select(b => b.GetString()).ToList();
        Assert.Contains("effective_date_missing", blockers);
        Assert.Contains("change_summary_missing", blockers);
        Assert.Contains("change_class_missing", blockers);

        var shortReason = await C(Author).PostAsJsonAsync($"{Wf}/submissions", Submit(versionId, fastTrack: true, justification: "urgent"));
        Assert.Equal("justification_too_short", Code(await Problem(shortReason, HttpStatusCode.UnprocessableEntity)));
        Assert.Equal("draft", await VersionStatusAsync(versionId));

        // Someone who can't submit this document gets 403 or 404, never a started workflow.
        var other = await C(Employee).PostAsJsonAsync($"{Wf}/submissions", Submit(versionId));
        Assert.True(other.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"{(int)other.StatusCode}");
        Assert.Equal(0, await Count($"SELECT count(*) FROM wf.instance WHERE subject_id = '{versionId}'"));
        Assert.NotEqual(Guid.Empty, documentId);
    }

    [Fact]
    public async Task Empty_mandatory_template_sections_block_the_submission()
    {
        // FS-M04-1 / AUT-03: a fresh POL draft has its mandatory sections but no text in them.
        var (_, _, versionId) = await DraftAsync(Author, "OPS", "Workflow Empty Sections Policy", writeSections: false);
        var preview = await Json(await C(Author).GetAsync($"{Wf}/submissions/preview?versionId={versionId}&changeClass=major"));
        var listed = preview.GetProperty("blockers").EnumerateArray().Select(b => b.GetString()).ToList();
        Assert.Contains("check:section_empty:purpose", listed);
        Assert.Contains("check:section_empty:scope", listed);

        var problem = await Problem(await C(Author).PostAsJsonAsync($"{Wf}/submissions", Submit(versionId)), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("submission_blocked", Code(problem));
        var blockers = problem.GetProperty("errors").GetProperty("blockers").EnumerateArray().Select(b => b.GetString()!).ToList();
        // The POL template's 7 mandatory sections, minus the revision history the platform fills itself.
        Assert.Equal(6, blockers.Count(b => b.StartsWith("check:section_empty:", StringComparison.Ordinal)));
        Assert.DoesNotContain("check:section_empty:history", blockers);
        Assert.Equal(0, await Count($"SELECT count(*) FROM wf.instance WHERE subject_id = '{versionId}'"));

        // Once every section has text the gate opens.
        await WriteSectionsAsync(Author, versionId);
        var checks = await Json(await C(Author).GetAsync($"/api/v1/aut/versions/{versionId}/submit-checks"));
        Assert.Contains(checks.EnumerateArray(), c => c.GetProperty("key").GetString() == "mandatory_sections" && c.GetProperty("ok").GetBoolean());
        // (Not submitted here: an open task for the OPS head would change other tests' counts; the happy path submits a written draft.)
        var after = await Json(await C(Author).GetAsync($"{Wf}/submissions/preview?versionId={versionId}&changeClass=major"));
        Assert.DoesNotContain(after.GetProperty("blockers").EnumerateArray(), b => b.GetString()!.StartsWith("check:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reject_needs_a_comment_and_returns_the_version_to_draft()
    {
        var (_, _, versionId) = await DraftAsync(Author, "OPS", "Workflow Reject Policy");
        var instanceId = (await SubmitAsync(Author, versionId)).GetProperty("instanceId").GetGuid();
        var task = await OpenTaskAsync(Nawaf, instanceId);
        var noComment = await C(Nawaf).PostAsJsonAsync($"{Wf}/tasks/{task.GetProperty("taskId").GetGuid()}/decision", new { decision = "reject" });
        Assert.Equal("comment_required", Code(await Problem(noComment, HttpStatusCode.UnprocessableEntity)));
        var rejected = await DecideAsync(Nawaf, instanceId, "reject", "Out of scope for Operations.");
        Assert.Equal("rejected", rejected.GetProperty("instanceStatus").GetString());
        Assert.Equal("draft", await VersionStatusAsync(versionId));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'wf.instance.rejected' AND object_id = '{instanceId}'"));
    }

    [Fact]
    public async Task Return_restarts_from_the_first_step_on_resubmission()
    {
        var (_, _, versionId) = await DraftAsync(Author, "OPS", "Workflow Return Policy");
        var first = (await SubmitAsync(Author, versionId)).GetProperty("instanceId").GetGuid();
        await DecideAsync(Nawaf, first, "approve");
        var returned = await DecideAsync(Faisal, first, "return", "Please define the scope in 1.2.");
        Assert.Equal("returned", returned.GetProperty("instanceStatus").GetString());
        Assert.Equal("draft", await VersionStatusAsync(versionId));

        var second = (await SubmitAsync(Author, versionId)).GetProperty("instanceId").GetGuid();
        Assert.NotEqual(first, second);
        // Policy — major change restarts from the first step: the unit head has it again.
        var again = await OpenTaskAsync(Nawaf, second);
        Assert.Equal("Unit head review", again.GetProperty("stepNameEn").GetString());
        Assert.Equal(1, await Count($"SELECT count(*) FROM wf.instance WHERE id = '{second}' AND previous_instance_id = '{first}'"));
    }

    [Fact]
    public async Task Request_information_pauses_the_workflow_until_the_author_replies()
    {
        var (_, _, versionId) = await DraftAsync(Author, "OPS", "Workflow Info Policy");
        var instanceId = (await SubmitAsync(Author, versionId)).GetProperty("instanceId").GetGuid();
        var paused = await DecideAsync(Nawaf, instanceId, "info", "Which teams does this cover?");
        Assert.Equal("info_requested", paused.GetProperty("instanceStatus").GetString());

        await Problem(await C(Faisal).PostAsJsonAsync($"{Wf}/instances/{instanceId}/info-reply", new { body = "x" }), HttpStatusCode.Forbidden);
        await Json(await C(Author).PostAsJsonAsync($"{Wf}/instances/{instanceId}/info-reply", new { body = "All Operations teams, including contractors." }));
        // The reply creates a fresh task for the same person; the decided "info" task stays as it was.
        var resumed = await OpenTaskAsync(Nawaf, instanceId);
        Assert.Equal("Unit head review", resumed.GetProperty("stepNameEn").GetString());
        Assert.Equal(1, await Count($"SELECT count(*) FROM wf.task WHERE instance_id = '{instanceId}' AND decision = 'info'"));
        var view = await Json(await C(Nawaf).GetAsync($"{Wf}/tasks/{resumed.GetProperty("code").GetString()}"));
        Assert.Contains(view.GetProperty("comments").EnumerateArray(), c => c.GetProperty("body").GetString()!.Contains("contractors"));
    }

    [Fact]
    public async Task SoD_removes_the_author_from_their_own_step_and_the_step_falls_back()
    {
        // Turki heads HR and writes this HR policy: he can't approve his own work, so the unit head step goes to the fallback (policy admins).
        var (_, _, versionId) = await DraftAsync(Turki, "HR", "Workflow SoD Policy");
        var instanceId = (await SubmitAsync(Turki, versionId)).GetProperty("instanceId").GetGuid();
        Assert.Equal(0, await Count($"SELECT count(*) FROM wf.task t JOIN iam.\"user\" u ON u.id = t.assignee_id WHERE t.instance_id = '{instanceId}' AND u.email LIKE 'turki.%'"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'wf.sod.excluded' AND object_id = '{instanceId}'"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'wf.step.unassignable' AND object_id = '{instanceId}'"));
        var reem = await OpenTaskAsync(Reem, instanceId);
        Assert.Equal("Unit head review", reem.GetProperty("stepNameEn").GetString());
    }

    [Fact]
    public async Task Sla_sweep_sends_each_milestone_once()
    {
        var (_, _, versionId) = await DraftAsync(Author, "OPS", "Workflow SLA Policy");
        var instanceId = (await SubmitAsync(Author, versionId)).GetProperty("instanceId").GetGuid();
        var task = await OpenTaskAsync(Nawaf, instanceId);
        var code = task.GetProperty("code").GetString();
        var first = await Json(await C(Reem).PostAsync($"{Wf}/dev/sla?task={code}&workingDays=5", null));
        Assert.True(first.GetProperty("escalations").GetInt32() >= 1, first.ToString());
        var marks = await Count($"SELECT count(*) FROM wf.sla_mark m JOIN wf.task t ON t.id = m.task_id WHERE 'WT-' || t.number = '{code}'");
        Assert.True(marks >= 3);
        var second = await Json(await C(Reem).PostAsync($"{Wf}/dev/sla", null));
        Assert.Equal(marks, await Count($"SELECT count(*) FROM wf.sla_mark m JOIN wf.task t ON t.id = m.task_id WHERE 'WT-' || t.number = '{code}'"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM wf.task WHERE 'WT-' || number = '{code}' AND escalation_level >= 1"));
        Assert.True(second.GetProperty("checked").GetInt32() >= 1);
    }

    [Fact]
    public async Task Templates_validate_before_publish_and_need_config_documents()
    {
        await Problem(await C(Employee).GetAsync($"{Wf}/templates"), HttpStatusCode.Forbidden);
        var list = await Json(await C(Reem).GetAsync($"{Wf}/templates"));
        Assert.Contains(list.EnumerateArray(), t => t.GetProperty("key").GetString() == "policy-major" && t.GetProperty("version").GetInt32() == 3);

        var created = await Json(await C(Reem).PostAsJsonAsync($"{Wf}/templates", new { nameEn = "IT test route " + Guid.NewGuid().ToString("N")[..6], nameAr = "مسار اختبار" }));
        var id = created.GetProperty("id").GetGuid();
        var bad = new
        {
            nameEn = created.GetProperty("nameEn").GetString(), nameAr = "مسار اختبار", priority = 900,
            graph = new { nodes = new object[] { new { id = "s1", kind = "step", nameEn = "Check", nameAr = "تحقق", slaDays = 0 } } },
            selector = new { docTypes = new[] { "FRM" } }, restartFrom = "first", fastTrack = false,
        };
        await Json(await C(Reem).PutAsJsonAsync($"{Wf}/templates/{id}/draft", bad));
        var problem = await Problem(await C(Reem).PostAsync($"{Wf}/templates/{id}/publish", null), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("graph_invalid", Code(problem));
        var errors = problem.GetProperty("errors").GetProperty("s1").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Contains("missing_assignee", errors);
        Assert.Contains("sla_invalid", errors);

        var good = new
        {
            bad.nameEn, bad.nameAr, bad.priority, bad.selector, bad.restartFrom, bad.fastTrack,
            graph = new { nodes = new object[] { new { id = "s1", kind = "step", nameEn = "Check", nameAr = "تحقق", slaDays = 2, assignee = new { type = "head", unit = "document" } } } },
        };
        await Json(await C(Reem).PutAsJsonAsync($"{Wf}/templates/{id}/draft", good));
        var published = await Json(await C(Reem).PostAsync($"{Wf}/templates/{id}/publish", null));
        Assert.Equal(1, published.GetProperty("currentVersion").GetInt32());
        // Nothing changed since: a second publish is refused instead of adding an identical v2.
        Assert.Equal("nothing_to_publish", Code(await Problem(await C(Reem).PostAsync($"{Wf}/templates/{id}/publish", null), HttpStatusCode.Conflict)));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'wf.template.published' AND object_id = '{created.GetProperty("key").GetString()}'"));
    }

    [Fact]
    public async Task Delegations_refuse_overlaps_and_ineligible_delegates()
    {
        var start = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(40));
        var sara = await C(Yousef).PostAsJsonAsync($"{Wf}/delegations", new { toUserId = await IdOfAsync("sara"), startsOn = start, endsOn = start.AddDays(3) });
        Assert.Equal("delegate_ineligible", Code(await Problem(sara, HttpStatusCode.UnprocessableEntity)));

        var ok = await Json(await C(Yousef).PostAsJsonAsync($"{Wf}/delegations", new { toUserId = await IdOfAsync("turki"), startsOn = start, endsOn = start.AddDays(3) }));
        var overlap = await C(Yousef).PostAsJsonAsync($"{Wf}/delegations", new { toUserId = await IdOfAsync("nawaf"), startsOn = start.AddDays(2), endsOn = start.AddDays(5) });
        Assert.Equal("delegation_overlap", Code(await Problem(overlap, HttpStatusCode.Conflict)));
        var backwards = await C(Yousef).PostAsJsonAsync($"{Wf}/delegations", new { toUserId = await IdOfAsync("nawaf"), startsOn = start.AddDays(9), endsOn = start.AddDays(8) });
        Assert.Equal("invalid_range", Code(await Problem(backwards, HttpStatusCode.UnprocessableEntity)));
        Assert.Equal(HttpStatusCode.NoContent, (await C(Yousef).DeleteAsync($"{Wf}/delegations/{ok.GetProperty("id").GetGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Only_admins_reassign_and_only_to_eligible_people()
    {
        var (_, _, versionId) = await DraftAsync(Author, "OPS", "Workflow Reassign Policy");
        var instanceId = (await SubmitAsync(Author, versionId)).GetProperty("instanceId").GetGuid();
        var task = await OpenTaskAsync(Nawaf, instanceId);
        var taskId = task.GetProperty("taskId").GetGuid();

        await Problem(await C(Nawaf).PostAsJsonAsync($"{Wf}/tasks/{taskId}/reassign", new { toUserId = await IdOfAsync("faisal"), reason = "Away" }), HttpStatusCode.Forbidden);
        var author = await C(Reem).PostAsJsonAsync($"{Wf}/tasks/{taskId}/reassign", new { toUserId = await IdOfAsync("noura"), reason = "Away" });
        Assert.Equal("reassign_ineligible", Code(await Problem(author, HttpStatusCode.UnprocessableEntity)));
        var moved = await Json(await C(Reem).PostAsJsonAsync($"{Wf}/tasks/{taskId}/reassign", new { toUserId = await IdOfAsync("faisal"), reason = "Nawaf is on leave" }));
        Assert.NotEqual(taskId, moved.GetProperty("taskId").GetGuid());
        Assert.Equal(1, await Count($"SELECT count(*) FROM wf.task WHERE id = '{taskId}' AND status = 'reassigned'"));
        await OpenTaskAsync(Faisal, instanceId);
    }

    private async Task ExecSuperAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(f.SuperConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private HttpRequestMessage DecisionRequest(Guid taskId, string key, string decision, string? comment = null) => new(HttpMethod.Post, $"{Wf}/tasks/{taskId}/decision")
    {
        Content = JsonContent.Create(new { decision, comment }),
        Headers = { { "Idempotency-Key", key } },
    };

    [Fact]
    public async Task A_repeated_decision_with_the_same_idempotency_key_is_replayed_once()
    {
        var (_, _, versionId) = await DraftAsync(Author, "OPS", "Workflow Idempotent Decision Policy");
        var instanceId = (await SubmitAsync(Author, versionId)).GetProperty("instanceId").GetGuid();
        var taskId = (await OpenTaskAsync(Nawaf, instanceId)).GetProperty("taskId").GetGuid();
        var key = $"{Guid.NewGuid()}:approve";

        var first = await C(Nawaf).SendAsync(DecisionRequest(taskId, key, "approve"));
        var second = await C(Nawaf).SendAsync(DecisionRequest(taskId, key, "approve"));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'wf.task.decided' AND object_id = (SELECT 'WT-' || number FROM wf.task WHERE id = '{taskId}')"));
        // Same key, different body: refused. A new key on a decided task: already decided.
        Assert.Equal(HttpStatusCode.Conflict, (await C(Nawaf).SendAsync(DecisionRequest(taskId, key, "reject", "Changed my mind"))).StatusCode);
        Assert.Equal("already_decided", Code(await Problem(await C(Nawaf).SendAsync(DecisionRequest(taskId, $"{Guid.NewGuid()}:approve", "approve")), HttpStatusCode.Conflict)));
    }

    [Fact]
    public async Task A_decision_on_content_that_changed_after_submit_is_refused()
    {
        var (_, _, versionId) = await DraftAsync(Author, "OPS", "Workflow Hash Check Policy");
        var instanceId = (await SubmitAsync(Author, versionId)).GetProperty("instanceId").GetGuid();
        var taskId = (await OpenTaskAsync(Nawaf, instanceId)).GetProperty("taskId").GetGuid();
        await ExecSuperAsync($"UPDATE ver.document_version SET content_hash = 'tampered' WHERE id = '{versionId}'");

        var res = await C(Nawaf).PostAsJsonAsync($"{Wf}/tasks/{taskId}/decision", new { decision = "approve" });
        Assert.Equal("subject_changed", Code(await Problem(res, HttpStatusCode.Conflict)));
        Assert.Equal(1, await Count($"SELECT count(*) FROM wf.task WHERE id = '{taskId}' AND status = 'open' AND decision IS NULL"));
    }

    [Fact]
    public async Task With_the_SoD_policy_off_the_author_approves_flagged_and_turning_it_on_blocks_the_decision()
    {
        const string Admin = "u09";
        try
        {
            var off = await C(Admin).PutAsJsonAsync("/api/v1/iam/sod-policy", new { blockSelfApproval = false, reason = "Small team during the audit week", confirm = true });
            Assert.True(off.IsSuccessStatusCode, await off.Content.ReadAsStringAsync());

            // Turki heads HR and writes this HR policy: with the policy off he keeps his own unit head step, and his decision is flagged.
            var (_, _, v1) = await DraftAsync(Turki, "HR", "Workflow SoD Off Policy");
            var i1 = (await SubmitAsync(Turki, v1)).GetProperty("instanceId").GetGuid();
            var t1 = (await OpenTaskAsync(Turki, i1)).GetProperty("taskId").GetGuid();
            await DecideAsync(Turki, i1, "approve");
            Assert.Equal(1, await Count($"SELECT count(*) FROM wf.task WHERE id = '{t1}' AND decision = 'approve' AND sod_disabled"));

            // A second one assigned while off, then the policy goes back on: the decision itself is refused.
            var (_, _, v2) = await DraftAsync(Turki, "HR", "Workflow SoD Back On Policy");
            var i2 = (await SubmitAsync(Turki, v2)).GetProperty("instanceId").GetGuid();
            var t2 = (await OpenTaskAsync(Turki, i2)).GetProperty("taskId").GetGuid();
            (await C(Admin).PutAsJsonAsync("/api/v1/iam/sod-policy", new { blockSelfApproval = true })).EnsureSuccessStatusCode();
            var blocked = await C(Turki).PostAsJsonAsync($"{Wf}/tasks/{t2}/decision", new { decision = "approve" });
            Assert.Equal("sod_violation", Code(await Problem(blocked, HttpStatusCode.Forbidden)));
            Assert.True((await Json(await C(Turki).GetAsync($"{Wf}/tasks/WT-{await Count($"SELECT number FROM wf.task WHERE id = '{t2}'")}"))).GetProperty("sodBlocked").GetBoolean());
        }
        finally
        {
            (await C(Admin).PutAsJsonAsync("/api/v1/iam/sod-policy", new { blockSelfApproval = true })).EnsureSuccessStatusCode();
        }
    }

    [Fact]
    public async Task Delegating_a_task_to_an_editor_of_the_version_is_refused()
    {
        // Faisal co-edits the draft, so he is conflicted for this instance and can't receive Nawaf's task.
        var (code, _, versionId) = await DraftAsync(Author, "OPS", "Workflow Delegate Editor Policy");
        await ExecSuperAsync($"UPDATE ver.document_version SET editors = array_append(editors, '{await IdOfAsync("faisal")}'::uuid) WHERE id = '{versionId}'");
        var instanceId = (await SubmitAsync(Author, versionId)).GetProperty("instanceId").GetGuid();
        var taskId = (await OpenTaskAsync(Nawaf, instanceId)).GetProperty("taskId").GetGuid();

        var editor = await C(Nawaf).PostAsJsonAsync($"{Wf}/tasks/{taskId}/delegate", new { toUserId = await IdOfAsync("faisal"), note = "Please cover" });
        Assert.Equal("delegate_ineligible", Code(await Problem(editor, HttpStatusCode.UnprocessableEntity)));
        var self = await C(Nawaf).PostAsJsonAsync($"{Wf}/tasks/{taskId}/delegate", new { toUserId = await IdOfAsync("nawaf"), note = (string?)null });
        Assert.Equal("delegate_ineligible", Code(await Problem(self, HttpStatusCode.UnprocessableEntity)));
        var ok = await Json(await C(Nawaf).PostAsJsonAsync($"{Wf}/tasks/{taskId}/delegate", new { toUserId = await IdOfAsync("ibrahim"), note = "On leave" }));
        Assert.NotEqual(taskId, ok.GetProperty("taskId").GetGuid());
        Assert.Contains(code, (await OpenTaskAsync(Ibrahim, instanceId)).GetProperty("documentCode").GetString());
    }

    [Fact]
    public async Task A_leavers_open_tasks_move_to_the_fallback()
    {
        const string Admin = "u09";
        var (_, _, versionId) = await DraftAsync(Author, "OPS", "Workflow Leaver Policy");
        var instanceId = (await SubmitAsync(Author, versionId)).GetProperty("instanceId").GetGuid();
        var opened = await OpenTaskAsync(Nawaf, instanceId);
        var taskId = opened.GetProperty("taskId").GetGuid();
        var taskCode = opened.GetProperty("code").GetString();
        var nawaf = await IdOfAsync("nawaf");
        var dispatcher = ActivatorUtilities.CreateInstance<Epms.Kernel.Events.OutboxDispatcher>(f.Services);
        (await C(Admin).PostAsync($"/api/v1/iam/users/{nawaf}/suspend", null)).EnsureSuccessStatusCode();
        try
        {
            while (await dispatcher.DispatchTenantAsync(f.Nour.Id, default) > 0) { }
            await f.DrainJobsAsync();
            Assert.Equal(1, await Count($"SELECT count(*) FROM wf.task WHERE id = '{taskId}' AND status = 'reassigned' AND end_reason = 'assignee_left'"));
            Assert.Equal(1, await Count($"SELECT count(*) FROM wf.task WHERE instance_id = '{instanceId}' AND status = 'open' AND assignee_id <> '{nawaf}'"));
            // Scoped to this task: other tests in the shared database leave Nawaf (OPS head) other open tasks, each moved once too.
            Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'wf.task.reassigned' AND object_id = '{taskCode}' AND after->>'reason' = 'assignee_left' AND before->>'assignee' = '{nawaf}'"));
            // G-M02-3: the organisation administrators are told the OPS head left (one notice each, deduplicated). The notice is raised by
            // Adm's handler job, so its own delivery needs another dispatch round.
            for (var i = 0; i < 3; i++) { while (await dispatcher.DispatchTenantAsync(f.Nour.Id, default) > 0) { } await f.DrainJobsAsync(); }
            Assert.True(await Count($"SELECT count(*) FROM ntf.notification n JOIN iam.\"user\" u ON u.id = n.user_id WHERE n.event_key = 'org.head_vacant' AND u.email = 'abdullah.almutairi@nour.example'") >= 1);
            Assert.Equal(0, await Count($"SELECT count(*) FROM ntf.notification WHERE event_key = 'org.head_vacant' AND user_id = '{nawaf}'"));
        }
        finally
        {
            (await C(Admin).PostAsync($"/api/v1/iam/users/{nawaf}/reactivate", null)).EnsureSuccessStatusCode();
            while (await dispatcher.DispatchTenantAsync(f.Nour.Id, default) > 0) { }
            await f.DrainJobsAsync();
            // Suspension marked OPS "head vacant" (BR-12) and reactivation rightly leaves it so; restore the seed for the other tests.
            await ExecSuperAsync($"UPDATE adm.org_unit SET head_vacant = false WHERE head_user_id = '{nawaf}'");
        }
    }

    [Fact]
    public async Task Workflow_rows_are_tenant_isolated()
    {
        Assert.True(await Count("SELECT count(*) FROM wf.task") > 0);
        Assert.Equal(0, await f.ScalarAsync("SELECT count(*) FROM wf.task", f.TestB.Id, f.AppConnectionString));
        Assert.Equal(0, await f.ScalarAsync("SELECT count(*) FROM wf.template", f.TestB.Id, f.AppConnectionString));
        await Problem(await f.Client(tenant: "test-b", user: Faisal).GetAsync($"{Wf}/tasks/WT-2291"), HttpStatusCode.NotFound);
    }
}
