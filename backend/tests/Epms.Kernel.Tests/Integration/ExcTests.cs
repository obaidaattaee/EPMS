using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Epms.Modules.Exc.Application;
using Epms.Modules.Pub.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M14 integration on the Nour seed with the real M08 engine in-process: request validation, risk routing and the approval chain, SoD (requester,
/// manager alone, policy off), scope (SDC-05), matrix filter, audited export, revoke, the expiry sweep (once per offset, then Expired and close),
/// renewal (approved and rejected), BR-22 auto-close with redelivery, settings and the permission matrix.
/// </summary>
[Collection("epms")]
public sealed class ExcTests(EpmsFixture f)
{
    private const string Sara = "u01", Noura = "u03", Reem = "u05", Omar = "u06", Lina = "u07", Admin = "u09", Turki = "u12", Yousef = "u14",
        Saad = "u19", Waleed = "u26", Report31 = "u31";
    private const string Exc = "/api/v1/exceptions";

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

    private static HttpRequestMessage Create(object body)
    {
        var m = new HttpRequestMessage(HttpMethod.Post, Exc) { Content = JsonContent.Create(body) };
        m.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        return m;
    }

    private static object Body(string doc, string clause, int l, int i, string start, int months, string title = "Integration test", bool submit = true,
        string? justification = "Needed for the test") =>
        new { documentCode = doc, clauseKeys = new[] { clause }, titleEn = title, justification, likelihood = l, impact = i, startDate = start, months, submit };

    /// <summary>The first real (non-heading) clause of a published document, by stable key.</summary>
    private async Task<string> ClauseAsync(string doc) =>
        (await Json(await C(Reem).GetAsync($"{Exc}/documents/{doc}/clauses"))).GetProperty("items").EnumerateArray()
            .First(c => !c.GetProperty("heading").GetBoolean()).GetProperty("stableKey").GetString()!;

    private async Task<JsonElement> RequestAsync(string user, object body) => await Json(await C(user).SendAsync(Create(body)));

    private async Task<JsonElement> DetailAsync(string code, string user = Reem) => await Json(await C(user).GetAsync($"{Exc}/{code}"));

    private static string Code(JsonElement d) => d.GetProperty("row").GetProperty("code").GetString()!;
    private static Guid Id(JsonElement d) => d.GetProperty("row").GetProperty("id").GetGuid();
    private static string Status(JsonElement d) => d.GetProperty("row").GetProperty("status").GetString()!;

    private async Task<HttpResponseMessage> DecideAsync(string user, Guid task, string decision, string? comment = null) =>
        await C(user).PostAsJsonAsync($"/api/v1/wf/tasks/{task}/decision", new { decision, comment });

    /// <summary>Approves every open step as its assignee until the exception is decided.</summary>
    private async Task<JsonElement> ApproveAllAsync(string code)
    {
        var handles = new[] { Sara, Noura, Reem, Omar, Turki, Yousef, Saad, "u02", "u04", "u20", "u21", "u22", "u28", "u30" };
        var ids = new Dictionary<Guid, string>();
        foreach (var h in handles) ids[(await C(h).GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetGuid()] = h;
        for (var round = 0; round < 6; round++)
        {
            var d = await DetailAsync(code);
            if (Status(d) != "pending") return d;
            var open = d.GetProperty("route").EnumerateArray().SelectMany(s => s.GetProperty("tasks").EnumerateArray())
                .First(t => t.GetProperty("status").GetString() == "open");
            var who = ids[open.GetProperty("assignee").GetProperty("id").GetGuid()];
            await Json(await DecideAsync(who, open.GetProperty("taskId").GetGuid(), "approve"));
        }
        return await DetailAsync(code);
    }

    private async Task<SweepResult> SweepAsync(DateOnly asOf)
    {
        await using var scope = await f.TenantScope(f.Nour);
        return await scope.ServiceProvider.GetRequiredService<ExpirySweep>().RunAsync(asOf, default);
    }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3));

    // ── request ──

    [Fact]
    public async Task Request_is_routed_by_risk_and_the_chain_ends_approved()
    {
        var d = await RequestAsync(Sara, Body("POL-IT-0012", "3.4", 3, 5, "2026-12-10", 6));
        Assert.Equal("pending", Status(d));
        Assert.Equal(15, d.GetProperty("row").GetProperty("riskScore").GetInt32());
        Assert.Equal("high", d.GetProperty("row").GetProperty("riskLevel").GetString());
        Assert.Equal("2027-06-10", d.GetProperty("row").GetProperty("expiryDate").GetString());
        // The mockup tracker: Document owner → Compliance officer → CIO (high risk).
        Assert.Equal(["Document owner", "Compliance officer", "CIO (high risk)"],
            d.GetProperty("route").EnumerateArray().Select(s => s.GetProperty("nameEn").GetString()!).ToArray());
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'exception.submitted' AND object_id = '{Code(d)}'"));

        // The requester never holds a task; forging a decision is a SoD violation, and it is audited.
        var sara = (await C(Sara).GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetGuid();
        Assert.DoesNotContain(d.GetProperty("route").EnumerateArray().SelectMany(s => s.GetProperty("tasks").EnumerateArray()),
            t => t.GetProperty("assignee").GetProperty("id").GetGuid() == sara);
        var first = d.GetProperty("route")[0].GetProperty("tasks")[0].GetProperty("taskId").GetGuid();
        var p = await Problem(await DecideAsync(Sara, first, "approve"), HttpStatusCode.Forbidden);
        Assert.Equal("sod_violation", p.GetProperty("code").GetString());
        Assert.True(await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'wf.decision.sod_refused' AND object_id = '{first}'") >= 1);

        // Approvers see it in Approvals › Exceptions with the risk label.
        var inbox = await Json(await C(Noura).GetAsync("/api/v1/wf/tasks/mine?kind=exceptions"));
        Assert.Contains(inbox.GetProperty("extra").EnumerateArray(), r => r.GetProperty("code").GetString() == Code(d)
            && r.GetProperty("riskLabel").GetString() == "high:15");

        var done = await ApproveAllAsync(Code(d));
        Assert.Equal("approved", Status(done));
        Assert.NotEqual(JsonValueKind.Null, done.GetProperty("decidedAt").ValueKind);
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Exc.Approved' AND payload::text LIKE '%{Code(d)}%'"));
    }

    [Fact]
    public async Task Exception_notifications_name_the_exception_only_for_people_who_may_see_it()
    {
        // FS-M07-2 / NTF-04: the approver gets "Approval needed: EXC-… <title>"; someone outside the exception gets the generic sentence.
        var d = await RequestAsync(Sara, Body("POL-IT-0012", "3.4", 1, 2, "2026-12-20", 3, "Notification title check"));
        var code = Code(d);
        var dispatcher = Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<Epms.Kernel.Events.OutboxDispatcher>(f.Services);
        async Task FlushAsync()
        {
            for (var i = 0; i < 3; i++) { while (await dispatcher.DispatchTenantAsync(f.Nour.Id, default) > 0) { } await f.DrainJobsAsync(); }
        }
        await FlushAsync();
        static IEnumerable<JsonElement> Items(JsonElement inbox, string code) =>
            inbox.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("deepLink").GetString()!.EndsWith($"/exceptions/{code}", StringComparison.Ordinal));

        var approver = Items(await Json(await C(Noura).GetAsync("/api/v1/ntf/inbox")), code).ToList();
        Assert.Contains(approver, i => i.GetProperty("titleEn").GetString() == $"Approval needed: {code} Notification title check");
        Assert.DoesNotContain(approver, i => i.GetProperty("titleEn").GetString()!.Contains("A document requires your attention", StringComparison.Ordinal));

        // Waleed can't open the exception; a notice about it (e.g. a reassigned task) must not reveal its title.
        await Problem(await C(Waleed).GetAsync($"{Exc}/{code}"), HttpStatusCode.NotFound);
        var waleed = (await C(Waleed).GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetGuid();
        await using (var scope = await f.TenantScope(f.Nour))
        {
            var sp = scope.ServiceProvider;
            await sp.GetRequiredService<Epms.Kernel.Data.IUnitOfWork>().ExecuteAsync(c => sp.GetRequiredService<Epms.Kernel.Notifications.INotifier>().RaiseAsync(
                new Epms.Kernel.Notifications.NotificationRequest("workflow.task.assigned", [waleed], new Epms.Kernel.Notifications.NotificationObject("exception", code),
                    new Dictionary<string, string> { ["version"] = "" }, $"it:{Guid.NewGuid():N}"), c));
        }
        await FlushAsync();
        var hidden = Assert.Single(Items(await Json(await C(Waleed).GetAsync("/api/v1/ntf/inbox")), code));
        Assert.DoesNotContain("Notification title check", hidden.GetProperty("titleEn").GetString());
        Assert.Contains("A document requires your attention", hidden.GetProperty("titleEn").GetString());
    }

    [Fact]
    public async Task Requests_are_validated()
    {
        var p = await Problem(await C(Sara).SendAsync(Create(Body("POL-IT-0012", "3.4", 1, 1, "2026-12-15", 13))), HttpStatusCode.BadRequest);
        Assert.Equal("exception_duration_exceeds_max", p.GetProperty("code").GetString());
        var ar = new HttpRequestMessage(HttpMethod.Post, Exc) { Content = JsonContent.Create(Body("POL-IT-0012", "3.4", 1, 1, "2026-12-15", 13)) };
        ar.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        ar.Headers.AcceptLanguage.ParseAdd("ar");
        Assert.Contains("منشأتك", (await Problem(await C(Sara).SendAsync(ar), HttpStatusCode.BadRequest)).GetProperty("title").GetString());

        var v = await Problem(await C(Sara).SendAsync(Create(Body("POL-IT-0012", "9.9.9", 1, 1, "2026-12-15", 3, justification: null))), HttpStatusCode.BadRequest);
        Assert.True(v.GetProperty("errors").TryGetProperty("justification", out _));
        Assert.True(v.GetProperty("errors").TryGetProperty("clauseKeys", out _));

        // A draft is "not published" for someone who can see drafts, and simply not found for someone who can't (no existence leak).
        p = await Problem(await C(Reem).SendAsync(Create(Body("PRC-OP-0008", "1", 1, 1, "2026-12-15", 3))), (HttpStatusCode)422);
        Assert.Equal("document_not_published", p.GetProperty("code").GetString());
        await Problem(await C(Sara).SendAsync(Create(Body("PRC-OP-0008", "1", 1, 1, "2026-12-15", 3))), HttpStatusCode.NotFound);

        // No exc.request: the auditor-only persona.
        await Problem(await C(Lina).SendAsync(Create(Body("POL-IT-0012", "3.4", 1, 1, "2026-12-15", 3))), HttpStatusCode.Forbidden);
        await Problem(await C(Lina).GetAsync($"{Exc}/mine"), HttpStatusCode.Forbidden);

        // A missing idempotency key is refused (a double click must never create two requests).
        await Problem(await C(Sara).PostAsJsonAsync(Exc, Body("POL-IT-0012", "3.4", 1, 1, "2026-12-15", 3)), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Supporting_evidence_is_attached_by_the_requester_and_read_by_people_who_see_the_exception()
    {
        var d = await RequestAsync(Sara, Body("POL-IT-0012", "3.4", 2, 2, "2026-12-20", 3, title: "Evidence test"));
        var (id, code) = (Id(d), Code(d));
        Assert.True(d.GetProperty("canAttach").GetBoolean());
        byte[] pdf = "%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF"u8.ToArray();
        var file = await FilePipelineTests.UploadAsync(f, C(Sara), "risk-assessment.pdf", pdf, "application/pdf", "exc");

        // Someone else's upload, or an upload to another module, can't be attached.
        var other = await FilePipelineTests.UploadAsync(f, C(Reem), "other.pdf", pdf, "application/pdf", "exc");
        await Problem(await C(Sara).PostAsJsonAsync($"{Exc}/{id}/attachments", new { fileId = other }), HttpStatusCode.NotFound);
        var sample = await FilePipelineTests.UploadAsync(f, C(Sara), "sample.pdf", pdf, "application/pdf", "sample");
        await Problem(await C(Sara).PostAsJsonAsync($"{Exc}/{id}/attachments", new { fileId = sample }), HttpStatusCode.NotFound);
        // Only the requester adds evidence.
        await Problem(await C(Reem).PostAsJsonAsync($"{Exc}/{id}/attachments", new { fileId = other }), HttpStatusCode.NotFound);

        var added = await Json(await C(Sara).PostAsJsonAsync($"{Exc}/{id}/attachments", new { fileId = file }));
        Assert.Equal("risk-assessment.pdf", added.GetProperty("name").GetString());
        await Problem(await C(Sara).PostAsJsonAsync($"{Exc}/{id}/attachments", new { fileId = file }), HttpStatusCode.Conflict);
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'exception.attachment_added' AND object_id = '{code}'"));

        // The approver on the route sees and downloads it; someone unrelated gets 404 (no existence leak).
        var listed = (await DetailAsync(code)).GetProperty("attachments").EnumerateArray().Single();
        Assert.Equal(file, listed.GetProperty("fileId").GetGuid());
        Assert.False(listed.GetProperty("canRemove").GetBoolean()); // Reem is not the requester
        var ids = new Dictionary<Guid, string>();
        foreach (var h in new[] { Noura, Reem, Omar, Turki, Yousef, Saad, "u02", "u04" })
            ids[(await C(h).GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetGuid()] = h;
        var approver = ids[d.GetProperty("route")[0].GetProperty("tasks")[0].GetProperty("assignee").GetProperty("id").GetGuid()];
        var got = await C(approver).GetAsync($"{Exc}/{code}/attachments/{file}");
        Assert.Equal(HttpStatusCode.OK, got.StatusCode);
        Assert.Equal(pdf, await got.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await C(Report31).GetAsync($"{Exc}/{code}/attachments/{file}")).StatusCode);

        // The requester removes it while pending (audited); once decided, evidence is frozen.
        Assert.Equal(HttpStatusCode.NoContent, (await C(Sara).DeleteAsync($"{Exc}/{id}/attachments/{file}")).StatusCode);
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'exception.attachment_removed' AND object_id = '{code}'"));
        await Json(await C(Sara).PostAsJsonAsync($"{Exc}/{id}/attachments", new { fileId = file }));
        Assert.Equal("approved", Status(await ApproveAllAsync(code)));
        await Problem(await C(Sara).DeleteAsync($"{Exc}/{id}/attachments/{file}"), HttpStatusCode.Conflict);
        Assert.False((await DetailAsync(code, Sara)).GetProperty("canAttach").GetBoolean());
    }

    // ── SoD ──

    [Fact]
    public async Task Manager_alone_gets_an_independent_compliance_step()
    {
        // Turki owns POL-HR-0010 and manages u31: a low-risk route would be "owner" only = the manager alone.
        var clause = (await Json(await C(Report31).GetAsync($"{Exc}/documents/POL-HR-0010/clauses"))).GetProperty("items")
            .EnumerateArray().First(c => !c.GetProperty("heading").GetBoolean()).GetProperty("stableKey").GetString()!;
        var d = await RequestAsync(Report31, Body("POL-HR-0010", clause, 1, 2, "2026-12-20", 3));
        Assert.True(d.GetProperty("sodAdjusted").GetBoolean());
        var steps = d.GetProperty("route").EnumerateArray().Select(s => s.GetProperty("nodeId").GetString()).ToList();
        Assert.Equal(["document_owner", "independent_review"], steps);
        Assert.Contains(d.GetProperty("events").EnumerateArray(), e => e.GetProperty("type").GetString() == "sod_adjusted");
        Assert.Equal("approved", Status(await ApproveAllAsync(Code(d))));
    }

    [Fact]
    public async Task Policy_off_lets_the_requester_decide_and_flags_it()
    {
        await Json(await C(Admin).PutAsJsonAsync("/api/v1/iam/sod-policy", new { blockSelfApproval = false, reason = "M14 integration test", confirm = true }));
        try
        {
            // Noura owns POL-IS-0001 and holds exc.approve: with the policy off, she is resolved as the owner approver.
            var clause = (await Json(await C(Noura).GetAsync($"{Exc}/documents/POL-IS-0001/clauses"))).GetProperty("items")
                .EnumerateArray().First(c => !c.GetProperty("heading").GetBoolean()).GetProperty("stableKey").GetString()!;
            var d = await RequestAsync(Noura, Body("POL-IS-0001", clause, 1, 1, "2026-12-20", 3));
            Assert.False(d.GetProperty("sodAdjusted").GetBoolean());
            var task = d.GetProperty("actions").GetProperty("myTaskId").GetGuid();
            var r = await Json(await DecideAsync(Noura, task, "approve"));
            Assert.True(r.GetProperty("sodDisabled").GetBoolean());
            Assert.Equal("approved", Status(await DetailAsync(Code(d))));
        }
        finally
        {
            await Json(await C(Admin).PutAsJsonAsync("/api/v1/iam/sod-policy", new { blockSelfApproval = true, reason = "M14 integration test done", confirm = true }));
        }
    }

    // ── register ──

    [Fact]
    public async Task Register_is_scoped_and_the_matrix_filters_it()
    {
        var all = await Json(await C(Reem).GetAsync($"{Exc}?limit=200"));
        Assert.True(all.GetProperty("total").GetInt32() >= 10);
        var mine = await Json(await C(Waleed).GetAsync($"{Exc}?limit=200"));
        var waleed = (await C(Waleed).GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetGuid();
        Assert.All(mine.GetProperty("items").EnumerateArray(), i => Assert.Equal(waleed, i.GetProperty("requester").GetProperty("id").GetGuid()));
        var requests = await Json(await C(Waleed).GetAsync($"{Exc}/mine"));
        Assert.Equal(mine.GetProperty("total").GetInt32(), requests.GetProperty("items").GetArrayLength());
        Assert.Contains(requests.GetProperty("items").EnumerateArray(), i => i.GetProperty("code").GetString() == "EXC-0044");

        var cells = (await Json(await C(Reem).GetAsync($"{Exc}/matrix"))).GetProperty("cells").EnumerateArray().ToList();
        Assert.Equal(25, cells.Count);
        var cell = cells.Single(c => c.GetProperty("likelihood").GetInt32() == 4 && c.GetProperty("impact").GetInt32() == 5);
        Assert.Equal(1, cell.GetProperty("count").GetInt32());
        var filtered = await Json(await C(Reem).GetAsync($"{Exc}?l=4&i=5&status=approved,pending"));
        Assert.Equal(["EXC-0041"], filtered.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("code").GetString()).ToArray());

        // Sorted by risk score, highest first.
        var scores = all.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("riskScore").GetInt32()).ToList();
        Assert.Equal(scores.OrderByDescending(s => s), scores);

        // Someone else's exception is "not found" for an employee; the document owner may open it.
        await Problem(await C(Sara).GetAsync($"{Exc}/EXC-0044"), HttpStatusCode.NotFound);
        await Json(await C(Noura).GetAsync($"{Exc}/EXC-0044"));
    }

    [Fact]
    public async Task Export_holds_only_the_filtered_rows_and_is_audited()
    {
        var before = await Count("SELECT count(*) FROM kernel.audit_event WHERE action = 'export.exceptions'");
        var r = await C(Reem).GetAsync($"{Exc}/export?status=pending");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var lines = (await r.Content.ReadAsStringAsync()).TrimStart('﻿').Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("code,title,document,clauses,requester,department,likelihood,impact,risk_score,risk_level,start,expiry,status,age_days", lines[0].Trim());
        Assert.True(lines.Length > 1);
        Assert.All(lines.Skip(1), l => Assert.Contains(",pending,", l));
        Assert.Equal(before + 1, await Count("SELECT count(*) FROM kernel.audit_event WHERE action = 'export.exceptions'"));
        await Problem(await C(Sara).GetAsync($"{Exc}/export"), HttpStatusCode.Forbidden);
    }

    // ── revoke ──

    [Fact]
    public async Task Only_compliance_revokes_and_only_approved_exceptions()
    {
        var d = await RequestAsync(Sara, Body("POL-IT-0012", "3.4", 1, 2, "2026-12-15", 3, "Revoke test"));
        var p = await Problem(await C(Omar).PostAsJsonAsync($"{Exc}/{Id(d)}/revoke", new { reason = "New risk" }), HttpStatusCode.Conflict);
        Assert.Equal("invalid_transition", p.GetProperty("code").GetString());
        await ApproveAllAsync(Code(d));
        await Problem(await C(Reem).PostAsJsonAsync($"{Exc}/{Id(d)}/revoke", new { reason = "New risk" }), HttpStatusCode.Forbidden);
        Assert.False((await DetailAsync(Code(d), Reem)).GetProperty("actions").GetProperty("canRevoke").GetBoolean());
        await Problem(await C(Omar).PostAsJsonAsync($"{Exc}/{Id(d)}/revoke", new { reason = "" }), HttpStatusCode.BadRequest);
        var revoked = await Json(await C(Omar).PostAsJsonAsync($"{Exc}/{Id(d)}/revoke", new { reason = "Vendor breach reported" }));
        Assert.Equal("revoked", Status(revoked));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'exception.revoked' AND object_id = '{Code(d)}' AND after::text LIKE '%Vendor breach%'"));
        // Auditors read, never act.
        var lina = await DetailAsync(Code(d), Lina);
        Assert.True(lina.GetProperty("actions").GetProperty("readOnly").GetBoolean());
    }

    // ── expiry, renewal ──

    [Fact]
    public async Task Sweep_reminds_once_per_offset_then_expires_and_compliance_closes()
    {
        var start = Today.AddMonths(-3).AddDays(10);
        var d = await RequestAsync(Sara, Body("POL-IT-0012", "3.4", 1, 3, start.ToString("yyyy-MM-dd"), 3, "Sweep test"));
        d = await ApproveAllAsync(Code(d));
        var expiry = DateOnly.Parse(d.GetProperty("row").GetProperty("expiryDate").GetString()!);
        var id = Id(d);

        var first = await SweepAsync(expiry.AddDays(-30));
        Assert.True(first.Reminded >= 1);
        Assert.Equal(1, await Count($"SELECT count(*) FROM exc.reminder_log WHERE exception_id = '{id}' AND days_before = 30"));
        await SweepAsync(expiry.AddDays(-29));
        Assert.Equal(1, await Count($"SELECT count(*) FROM exc.reminder_log WHERE exception_id = '{id}'"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Exc.Expiring' AND payload::text LIKE '%{Code(d)}%'"));

        // The expiry date is the last valid day.
        await SweepAsync(expiry);
        Assert.Equal("approved", Status(await DetailAsync(Code(d))));
        await SweepAsync(expiry.AddDays(1));
        Assert.Equal("expired", Status(await DetailAsync(Code(d))));
        var kpis = await Json(await C(Reem).GetAsync($"{Exc}/kpis"));
        Assert.True(kpis.GetProperty("expired").GetInt32() >= 1);

        await Problem(await C(Omar).PostAsJsonAsync($"{Exc}/{id}/close", new { reason = "" }), HttpStatusCode.BadRequest);
        var closed = await Json(await C(Omar).PostAsJsonAsync($"{Exc}/{id}/close", new { reason = "Vendor contract ended" }));
        Assert.Equal("closed", Status(closed));
        Assert.Equal("remediated", closed.GetProperty("closedReason").GetString());
    }

    [Fact]
    public async Task Renewal_reruns_approval_and_replaces_the_original_only_when_approved()
    {
        var start = Today.AddMonths(-3).AddDays(15);
        var original = await ApproveAllAsync(Code(await RequestAsync(Sara, Body("POL-IT-0012", "3.4", 1, 2, start.ToString("yyyy-MM-dd"), 3, "Renewal test"))));
        var expiry = DateOnly.Parse(original.GetProperty("row").GetProperty("expiryDate").GetString()!);
        Assert.True(original.GetProperty("actions").GetProperty("canRenew").GetBoolean());

        // A rejected renewal leaves the original running.
        var r1 = await Json(await C(Sara).PostAsJsonAsync($"{Exc}/{Id(original)}/renew", new { months = 6 }));
        Assert.Equal("pending", Status(r1));
        Assert.Equal(Code(original), r1.GetProperty("row").GetProperty("renewalOfCode").GetString());
        await Problem(await C(Sara).PostAsJsonAsync($"{Exc}/{Id(original)}/renew", new { months = 6 }), HttpStatusCode.Conflict);
        var task = r1.GetProperty("route")[0].GetProperty("tasks")[0];
        var owner = task.GetProperty("assignee").GetProperty("id").GetGuid() ==
            (await C(Noura).GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetGuid() ? Noura : Omar;
        await Problem(await DecideAsync(owner, task.GetProperty("taskId").GetGuid(), "reject"), (HttpStatusCode)422);
        await Json(await DecideAsync(owner, task.GetProperty("taskId").GetGuid(), "reject", "Not this time"));
        Assert.Equal("rejected", Status(await DetailAsync(Code(r1))));
        Assert.Equal("approved", Status(await DetailAsync(Code(original))));

        // An approved renewal closes the original (renewed) and starts the day after it expires.
        var r2 = await Json(await C(Sara).PostAsJsonAsync($"{Exc}/{Id(original)}/renew", new { months = 6 }));
        Assert.Equal(expiry.AddDays(1).ToString("yyyy-MM-dd"), r2.GetProperty("row").GetProperty("startDate").GetString());
        Assert.Equal("approved", Status(await ApproveAllAsync(Code(r2))));
        var after = await DetailAsync(Code(original));
        Assert.Equal("closed", Status(after));
        Assert.Equal("renewed", after.GetProperty("closedReason").GetString());
    }

    // ── BR-22 ──

    [Fact]
    public async Task Retiring_a_document_closes_its_exceptions_once()
    {
        // POL-PR-0002 (owned by Dana): one approved, one pending, plus the seeded expired EXC-0039.
        var clause = await ClauseAsync("POL-PR-0002");
        var approved = await ApproveAllAsync(Code(await RequestAsync(Sara, Body("POL-PR-0002", clause, 1, 1, "2026-12-20", 3, "Retire test A"))));
        var pending = await RequestAsync(Sara, Body("POL-PR-0002", clause, 1, 1, "2026-12-20", 3, "Retire test B"));
        var docId = approved.GetProperty("documentId").GetGuid();
        await using (var scope = await f.TenantScope(f.Nour))
        {
            var handler = scope.ServiceProvider.GetRequiredService<RetiredHandler>();
            var evt = new DocumentRetired(docId, null, Guid.NewGuid(), Today, "Superseded");
            await handler.HandleAsync(evt, default);
            await handler.HandleAsync(evt, default); // redelivery changes nothing (SDC-07)
        }
        foreach (var code in new[] { Code(approved), Code(pending), "EXC-0039" })
        {
            var d = await DetailAsync(code);
            Assert.Equal("closed", Status(d));
            Assert.Equal("document_retired", d.GetProperty("closedReason").GetString());
        }
        var instance = (await DetailAsync(Code(pending))).GetProperty("route")[0].GetProperty("tasks")[0].GetProperty("status").GetString();
        Assert.Equal("cancelled", instance);
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Exc.Closed' AND payload::text LIKE '%{Code(pending)}%'"));
    }

    // ── settings ──

    [Fact]
    public async Task Settings_cap_durations_and_only_document_setup_edits_them()
    {
        await Problem(await C(Sara).PutAsJsonAsync($"{Exc}/settings", new { maxMonths = 6, expiryReminderDays = new[] { 30 } }), HttpStatusCode.Forbidden);
        await Problem(await C(Omar).PutAsJsonAsync($"{Exc}/routing-rules", new { rules = Array.Empty<object>() }), HttpStatusCode.Forbidden);
        try
        {
            var s = await Json(await C(Reem).PutAsJsonAsync($"{Exc}/settings", new { maxMonths = 6, expiryReminderDays = new[] { 30, 7 }, allowRenewal = true }));
            Assert.Equal([3, 6], s.GetProperty("durationChoices").EnumerateArray().Select(x => x.GetInt32()).ToArray());
            var p = await Problem(await C(Sara).SendAsync(Create(Body("POL-IT-0012", "3.4", 1, 1, "2026-12-15", 12))), HttpStatusCode.BadRequest);
            Assert.Equal("exception_duration_exceeds_max", p.GetProperty("code").GetString());

            // Two offsets → two reminders.
            var start = Today.AddMonths(-3).AddDays(20);
            var d = await ApproveAllAsync(Code(await RequestAsync(Sara, Body("POL-IT-0012", "3.4", 1, 1, start.ToString("yyyy-MM-dd"), 3, "Two reminders"))));
            var expiry = DateOnly.Parse(d.GetProperty("row").GetProperty("expiryDate").GetString()!);
            await SweepAsync(expiry.AddDays(-30));
            await SweepAsync(expiry.AddDays(-7));
            await SweepAsync(expiry.AddDays(-6));
            Assert.Equal(2, await Count($"SELECT count(*) FROM exc.reminder_log WHERE exception_id = '{Id(d)}'"));
            Assert.Equal(2, await Count($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Exc.Expiring' AND payload::text LIKE '%{Code(d)}%'"));
        }
        finally
        {
            await Json(await C(Reem).PutAsJsonAsync($"{Exc}/settings", new { maxMonths = 12, expiryReminderDays = new[] { 30 }, allowRenewal = true }));
        }

        // Routing rules: the type-specific rule wins over the risk-only one.
        var rules = await Json(await C(Reem).GetAsync($"{Exc}/routing-rules"));
        var templates = rules.GetProperty("templates").EnumerateArray().ToDictionary(t => t.GetProperty("key").GetString()!, t => t.GetProperty("id").GetGuid());
        var original = rules.GetProperty("rules").EnumerateArray().Select(r => new
        {
            documentTypeCode = r.GetProperty("documentTypeCode").GetString(), riskLevel = r.GetProperty("riskLevel").GetString(),
            templateId = r.GetProperty("templateId").GetGuid(),
        }).ToList();
        try
        {
            await Json(await C(Reem).PutAsJsonAsync($"{Exc}/routing-rules", new
            {
                rules = original.Append(new { documentTypeCode = (string?)"POL", riskLevel = (string?)"low", templateId = templates["exception-medium"] }).ToList(),
            }));
            var d = await RequestAsync(Sara, Body("POL-IT-0012", "3.4", 1, 1, "2026-12-15", 3, "Typed rule"));
            Assert.Equal(2, d.GetProperty("route").GetArrayLength());
            await Problem(await C(Reem).PutAsJsonAsync($"{Exc}/routing-rules", new { rules = new[] { new { riskLevel = "huge", templateId = Guid.NewGuid() } } }),
                HttpStatusCode.BadRequest);
        }
        finally
        {
            await Json(await C(Reem).PutAsJsonAsync($"{Exc}/routing-rules", new { rules = original }));
        }
    }

    [Fact]
    public async Task Exception_settings_and_routing_changes_show_in_the_configuration_history()
    {
        // G-M14-4 (ADM-10): both writes record a read-only version in the "exceptions" area, visible to document setup.
        var before = await Count("SELECT count(*) FROM adm.config_version WHERE area = 'exceptions'");
        var current = await Json(await C(Reem).GetAsync($"{Exc}/settings"));
        var days = current.GetProperty("expiryReminderDays").EnumerateArray().Select(x => x.GetInt32()).ToArray();
        await Json(await C(Reem).PutAsJsonAsync($"{Exc}/settings", new { maxMonths = current.GetProperty("maxMonths").GetInt32(), expiryReminderDays = days, allowRenewal = true }));
        var rules = (await Json(await C(Reem).GetAsync($"{Exc}/routing-rules"))).GetProperty("rules").EnumerateArray().Select(r => new
        {
            documentTypeCode = r.GetProperty("documentTypeCode").GetString(), riskLevel = r.GetProperty("riskLevel").GetString(), templateId = r.GetProperty("templateId").GetGuid(),
        }).ToList();
        await Json(await C(Reem).PutAsJsonAsync($"{Exc}/routing-rules", new { rules }));
        Assert.Equal(before + 2, await Count("SELECT count(*) FROM adm.config_version WHERE area = 'exceptions'"));
        var areas = await Json(await C(Reem).GetAsync("/api/v1/adm/config-versions/areas"));
        Assert.Contains("exceptions", areas.EnumerateArray().Select(a => a.GetString()));
        var list = await Json(await C(Reem).GetAsync("/api/v1/adm/config-versions?area=exceptions"));
        Assert.Contains(list.GetProperty("items").EnumerateArray(), v => v.GetProperty("objectKey").GetString() == "routing");
    }

    // ── feature flag (TEN-04) ──

    [Fact]
    public async Task Flag_off_hides_the_whole_module()
    {
        async Task Flag(bool on)
        {
            await using var conn = new Npgsql.NpgsqlConnection(f.SuperConnectionString);
            await conn.OpenAsync();
            await using var cmd = new Npgsql.NpgsqlCommand($"UPDATE kernel.feature_flag SET enabled = {on} WHERE tenant_id = '{f.Nour.Id}' AND key = 'exceptions'", conn);
            Assert.Equal(1, await cmd.ExecuteNonQueryAsync());
        }
        await Flag(false);
        try
        {
            var p = await Problem(await C(Reem).GetAsync(Exc), HttpStatusCode.NotFound);
            Assert.Equal("feature_disabled", p.GetProperty("code").GetString());
            await Problem(await C(Sara).SendAsync(Create(Body("POL-IT-0012", "3.4", 1, 1, "2026-12-15", 3))), HttpStatusCode.NotFound);
            var inbox = await Json(await C(Omar).GetAsync("/api/v1/wf/tasks/mine"));
            Assert.DoesNotContain(inbox.GetProperty("tabs").EnumerateArray(), t => t.GetProperty("key").GetString() == "exceptions");
            var flags = await Json(await C(Reem).GetAsync("/api/v1/kernel/flags"));
            Assert.False(flags.GetProperty("exceptions").GetBoolean());
        }
        finally { await Flag(true); }
        await Json(await C(Reem).GetAsync(Exc));
    }

    // ── permission matrix (10 role templates) ──

    [Theory]
    [InlineData(Sara, true, false, false)]      // employee
    [InlineData("u02", true, false, false)]     // manager
    [InlineData(Noura, true, false, false)]     // author
    [InlineData("u04", true, false, false)]     // approver
    [InlineData(Reem, true, true, false)]       // policy admin
    [InlineData(Omar, true, true, true)]        // compliance
    [InlineData(Lina, false, true, false)]      // auditor
    [InlineData(Admin, true, false, false)]     // tenant admin (baseline employee: may request, sees only own)
    public async Task Permission_matrix(string user, bool request, bool register, bool revoke)
    {
        var mine = await C(user).GetAsync($"{Exc}/mine");
        Assert.Equal(request ? HttpStatusCode.OK : HttpStatusCode.Forbidden, mine.StatusCode);
        var export = await C(user).GetAsync($"{Exc}/export?status=closed");
        Assert.Equal(register ? HttpStatusCode.OK : HttpStatusCode.Forbidden, export.StatusCode);
        var list = await Json(await C(user).GetAsync($"{Exc}?limit=200"));
        if (register) Assert.True(list.GetProperty("total").GetInt32() >= 10);
        var detail = await C(user).GetAsync($"{Exc}/EXC-0045");
        Assert.Equal(register ? HttpStatusCode.OK : HttpStatusCode.NotFound, detail.StatusCode);
        if (register) Assert.Equal(revoke, (await Json(detail)).GetProperty("actions").GetProperty("canRevoke").GetBoolean());
    }
}
