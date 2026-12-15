using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Epms.Kernel.Events;
using Epms.Modules.Att.Application;
using Epms.Modules.Versions.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M10 integration on the Nour seed: Sara's seeded requests and campaigns; publish → requests for the audience; the server-side gate (read proof,
/// heartbeat cap, statement hash, agreement), the immutable record with audit; a minor version moves open requests and a major one cancels them;
/// decline with the HR link; the sweep (overdue, reminders, escalations, idempotent); the manager's team scope; campaigns with mass confirmation;
/// evidence export scopes and the CSV guard; offline records; RLS.
/// </summary>
[Collection("epms")]
public sealed class AttTests(EpmsFixture f)
{
    private const string Sara = "u01", Khalid = "u02", Author = "u03", Reem = "u05", Omar = "u06";
    private const string Att = "/api/v1/att";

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

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;
    private Task<long> Count(string sql) => f.ScalarAsync(sql, f.Nour.Id, f.AppConnectionString);

    private async Task Expect(long expected, string sql)
    {
        var actual = await Count(sql);
        Assert.True(actual == expected, $"expected {expected}, got {actual}: {sql}");
    }

    /// <summary>For rows written by a background fan-out: polls for up to 15 s, then asserts.</summary>
    private async Task ExpectEventually(long expected, string sql)
    {
        for (var i = 0; i < 30 && await Count(sql) != expected; i++)
        {
            await DispatchAsync();
            await Task.Delay(500);
        }
        await Expect(expected, sql);
    }

    private async Task ExecSuperAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(f.SuperConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<Guid> GuidAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(f.SuperConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        return (Guid)(await cmd.ExecuteScalarAsync())!;
    }

    private Task<Guid> UserIdAsync(string email) => GuidAsync($"SELECT id FROM iam.\"user\" WHERE email = '{email}'");
    private const string SaraEmail = "sara.alqahtani@nour.example";

    private async Task DispatchAsync()
    {
        var dispatcher = ActivatorUtilities.CreateInstance<OutboxDispatcher>(f.Services);
        for (var i = 0; i < 4; i++)
        {
            while (await dispatcher.DispatchTenantAsync(f.Nour.Id, default) > 0) { }
            await f.DrainJobsAsync();
        }
    }

    private async Task<Guid> DocIdAsync(string code) =>
        (await Json(await C(Reem).GetAsync($"/api/v1/lib/documents/{code}"))).GetProperty("document").GetProperty("id").GetGuid();

    private async Task<Guid> CategoryAsync(string key) =>
        (await C(Author).GetFromJsonAsync<JsonElement>("/api/v1/lib/catalog")).GetProperty("categories").EnumerateArray()
            .First(c => c.GetProperty("key").GetString() == key).GetProperty("id").GetGuid();

    /// <summary>A new POL document with an approved first version (walked by the seeding port, as in PubTests).</summary>
    private async Task<(string Code, Guid DocumentId, Guid VersionId)> ApprovedAsync(string title)
    {
        var created = await Json(await C(Author).PostAsJsonAsync("/api/v1/aut/drafts", new
        {
            typeCode = "POL", start = "template",
            meta = new
            {
                titleEn = title, titleAr = "سياسة اختبار الإقرار", categoryId = await CategoryAsync("sec"), departmentCode = "IT", classification = "internal",
                masterLanguage = "en", custom = new Dictionary<string, string> { ["risk_rating"] = "medium", ["regulatory_reference"] = "NCA ECC 2-1" },
            },
        }));
        var documentId = created.GetProperty("documentId").GetGuid();
        var versionId = created.GetProperty("versionId").GetGuid();
        await using (var scope = await f.TenantScope(f.Nour))
            await scope.ServiceProvider.GetRequiredService<IVersionSeeding>().FreezeAsync(versionId, new SeedVersionSpec("1.0", "major", "approved", f.Clock.UtcNow), default);
        await ExecSuperAsync($"UPDATE lib.document SET status = 'approved' WHERE id = '{documentId}'");
        return (created.GetProperty("code").GetString()!, documentId, versionId);
    }

    private async Task<Guid> NextApprovedVersionAsync(Guid documentId, string label, string changeClass)
    {
        await using var scope = await f.TenantScope(f.Nour);
        var sp = scope.ServiceProvider;
        var published = await sp.GetRequiredService<IVersionQueries>().GetPublishedAsync(documentId, default);
        var owner = (await sp.GetRequiredService<Epms.Modules.Lib.Contracts.IDocumentCatalogue>().GetAsync(documentId, default))!.OwnerId;
        var draft = await sp.GetRequiredService<IVersionCommands>().CreateDraftAsync(documentId, owner, published!.Label, published.Id, default);
        await sp.GetRequiredService<IVersionSeeding>().FreezeAsync(draft.Id, new SeedVersionSpec(label, changeClass, "approved", f.Clock.UtcNow), default);
        return draft.Id;
    }

    private static object Unit(string code) => new { mode = "include", attr = "org_unit", values = new[] { code }, includeDescendants = true };
    private static object Everyone => new { mode = "include", attr = "all", values = Array.Empty<string>() };

    private async Task<Guid> PublishAsync(Guid versionId, object[] rules, int minSeconds = 30, bool scroll = true)
    {
        var r = await Json(await C(Reem).PostAsJsonAsync("/api/v1/pub/publications", new
        {
            versionId, when = "now", silent = false,
            audience = new { rules, dynamic = true },
            attestation = new { required = true, dueDays = 14, readProof = new { scrollToEnd = scroll, minReadingSeconds = minSeconds, openAttachments = false }, quizRequired = false },
        }));
        await DispatchAsync();
        return r.GetProperty("publicationId").GetGuid();
    }

    private async Task<JsonElement> PanelAsync(Guid docId, string user = Sara) => await Json(await C(user).GetAsync($"{Att}/documents/{docId}/my"));

    // ── Seed ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_seed_gives_Sara_her_requests_history_and_the_campaigns()
    {
        var open = (await Json(await C(Sara).GetAsync($"{Att}/mine?status=open"))).GetProperty("items").EnumerateArray()
            .ToDictionary(x => x.GetProperty("documentCode").GetString()!, x => x.GetProperty("status").GetString()!);
        Assert.Equal("overdue", open["POL-IT-0012"]);
        Assert.Equal("in_progress", open["POL-HR-0003"]);
        foreach (var code in new[] { "POL-LG-0004", "POL-PR-0002", "STD-IS-0004" }) Assert.Equal("assigned", open[code]);
        var summary = await Json(await C(Sara).GetAsync($"{Att}/mine/summary"));
        Assert.True(summary.GetProperty("completed").GetInt32() >= 7);
        Assert.Equal(12, summary.GetProperty("perMonth").GetArrayLength());

        var list = await Json(await C(Reem).GetAsync($"{Att}/campaigns"));
        var names = list.GetProperty("items").EnumerateArray().Select(c => c.GetProperty("nameEn").GetString()).ToList();
        Assert.Contains("Annual Code of Conduct 2026", names);
        Assert.Contains("Data Privacy Refresh", names);
        Assert.True(list.GetProperty("canManage").GetBoolean());
        var coc = list.GetProperty("items").EnumerateArray().First(c => c.GetProperty("nameEn").GetString() == "Annual Code of Conduct 2026");
        Assert.InRange(coc.GetProperty("pct").GetInt32(), 35, 65);
        // An employee manages no campaigns.
        await Problem(await C(Sara).GetAsync($"{Att}/campaigns"), HttpStatusCode.Forbidden);
    }

    // ── Publish → request → gate → record ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Publish_creates_requests_and_the_server_gate_decides_the_acknowledgment()
    {
        var (code, docId, v1) = await ApprovedAsync("Attestation Gate Policy");
        var pubId = await PublishAsync(v1, [Unit("FIN")]);
        var members = await Count($"SELECT count(*) FROM pub.audience_member WHERE publication_id = '{pubId}' AND removed_at IS NULL");
        Assert.True(members > 100);
        await Expect(members, $"SELECT count(*) FROM att.attestation WHERE version_id = '{v1}' AND status = 'assigned' AND publication_id = '{pubId}'");
        // One request per person and version, even if the event is handled twice.
        await Expect(0, $"SELECT count(*) FROM (SELECT user_id FROM att.attestation WHERE version_id = '{v1}' GROUP BY user_id HAVING count(*) > 1) x");

        var p = await PanelAsync(docId);
        var id = p.GetProperty("id").GetGuid();
        Assert.Equal(["scroll", "time"], p.GetProperty("missing").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.False(p.GetProperty("canAcknowledge").GetBoolean());
        var en = p.GetProperty("statements").EnumerateArray().First(s => s.GetProperty("language").GetString() == "en");
        Assert.StartsWith("I confirm that I have read and understood the Attestation Gate Policy (version 1.0)", en.GetProperty("text").GetString());
        var hash = en.GetProperty("hash").GetString()!;

        // A client that skips the reading steps is refused, whatever it sends.
        var skip = await Problem(await C(Sara).PostAsJsonAsync($"{Att}/{id}/acknowledge", new { language = "en", statementHash = hash, agree = true }), (HttpStatusCode)422);
        Assert.Equal("read_proof_not_met", Code(skip));
        Assert.Equal(["scroll", "time"], skip.GetProperty("errors").GetProperty("missing").EnumerateArray().Select(x => x.GetString()).ToArray());

        // Opening moves it to in progress; a beat claiming 999 s is capped.
        Assert.Equal("in_progress", (await Json(await C(Sara).PostAsync($"{Att}/{id}/open", null))).GetProperty("status").GetString());
        var beat = await Json(await C(Sara).PostAsJsonAsync($"{Att}/{id}/progress", new { scrollPct = 100, activeSecondsDelta = 999 }));
        Assert.InRange(beat.GetProperty("progress").GetProperty("activeSeconds").GetInt32(), 1, 20);
        Assert.Equal(["time"], beat.GetProperty("missing").EnumerateArray().Select(x => x.GetString()).ToArray());
        // Someone else's request is invisible.
        await Problem(await C(Khalid).PostAsJsonAsync($"{Att}/{id}/progress", new { scrollPct = 100 }), HttpStatusCode.NotFound);

        await ExecSuperAsync($"UPDATE att.read_progress SET active_seconds = 30 WHERE attestation_id = '{id}'");
        Assert.True((await PanelAsync(docId)).GetProperty("canAcknowledge").GetBoolean());

        Assert.Equal("agreement_required", Code(await Problem(await C(Sara).PostAsJsonAsync($"{Att}/{id}/acknowledge", new { language = "en", statementHash = hash, agree = false }), (HttpStatusCode)422)));
        Assert.Equal("language_invalid", Code(await Problem(await C(Sara).PostAsJsonAsync($"{Att}/{id}/acknowledge", new { language = "fr", statementHash = hash, agree = true }), (HttpStatusCode)422)));
        Assert.Equal("statement_changed", Code(await Problem(await C(Sara).PostAsJsonAsync($"{Att}/{id}/acknowledge", new { language = "en", statementHash = new string('0', 64), agree = true }), (HttpStatusCode)422)));

        var done = await C(Sara).PostAsJsonAsync($"{Att}/{id}/acknowledge", new { language = "en", statementHash = hash, agree = true });
        await Json(done);
        await Expect(1, $"SELECT count(*) FROM att.attestation WHERE id = '{id}' AND status = 'completed' AND language = 'en' AND statement_hash = '{hash}' AND version_label = 'v1.0' AND completed_at IS NOT NULL AND late = false AND retain_until >= (current_date + interval '7 years')::date");
        await Expect(1, $"SELECT count(*) FROM kernel.audit_event WHERE action = 'att.attestation.completed' AND object_id = '{id}'");
        await Expect(1, $"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Att.Completed' AND payload->>'attestationId' = '{id}'");
        // Done is done: a second acknowledgment is refused and the row can't be changed, even by the application role.
        Assert.Equal("attestation_closed", Code(await Problem(await C(Sara).PostAsJsonAsync($"{Att}/{id}/acknowledge", new { language = "en", statementHash = hash, agree = true }), HttpStatusCode.Conflict)));
        await using var conn = new NpgsqlConnection(f.AppConnectionString);
        await conn.OpenAsync();
        await using (var set = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{f.Nour.Id}', false)", conn)) await set.ExecuteNonQueryAsync();
        await using (var upd = new NpgsqlCommand($"UPDATE att.attestation SET language = 'ar' WHERE id = '{id}'", conn))
            await Assert.ThrowsAsync<PostgresException>(() => upd.ExecuteNonQueryAsync());
        await using (var del = new NpgsqlCommand($"DELETE FROM att.attestation WHERE id = '{id}'", conn))
            await Assert.ThrowsAsync<PostgresException>(() => del.ExecuteNonQueryAsync());

        // History shows it, and the single evidence PDF is Sara's alone.
        var history = await Json(await C(Sara).GetAsync($"{Att}/mine?status=history"));
        Assert.Contains(history.GetProperty("items").EnumerateArray(), x => x.GetProperty("documentCode").GetString() == code);
        await Problem(await C(Khalid).GetAsync($"{Att}/{id}/evidence.pdf"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_minor_version_moves_open_requests_and_a_major_one_cancels_them()
    {
        var (_, docId, v1) = await ApprovedAsync("Attestation Versions Policy");
        await PublishAsync(v1, [Unit("FIN")]);
        var open = await Count($"SELECT count(*) FROM att.attestation WHERE version_id = '{v1}' AND status IN ('assigned','in_progress','overdue')");
        Assert.True(open > 100);

        var v2 = await NextApprovedVersionAsync(docId, "1.1", "minor");
        await PublishAsync(v2, [Unit("FIN")]);
        await Expect(0, $"SELECT count(*) FROM att.attestation WHERE version_id = '{v1}' AND status IN ('assigned','in_progress','overdue')");
        await Expect(open, $"SELECT count(*) FROM att.attestation WHERE version_id = '{v2}' AND status IN ('assigned','in_progress','overdue') AND version_label = 'v1.1'");

        var v3 = await NextApprovedVersionAsync(docId, "2.0", "major");
        await PublishAsync(v3, [Unit("FIN")]);
        await Expect(open, $"SELECT count(*) FROM att.attestation WHERE version_id = '{v2}' AND status = 'cancelled' AND cancel_reason = 'superseded_by_major'");
        await Expect(open, $"SELECT count(*) FROM att.attestation WHERE version_id = '{v3}' AND status = 'assigned'");
    }

    [Fact]
    public async Task Decline_needs_a_reason_and_opens_an_HR_case_when_the_type_has_the_link()
    {
        var (_, docId, v1) = await ApprovedAsync("Attestation Decline Policy");
        await PublishAsync(v1, [Unit("FIN")]);
        var id = (await PanelAsync(docId)).GetProperty("id").GetGuid();
        var before = await Json(await C(Reem).GetAsync($"{Att}/disciplinary/POL"));
        await Json(await C(Reem).PutAsJsonAsync($"{Att}/disciplinary/POL", new { enabled = true, thresholdDays = 30, channel = "notification", version = before.GetProperty("version").GetInt64() == 0 ? (long?)null : before.GetProperty("version").GetInt64() }));
        try
        {
            Assert.Equal("reason_required", Code(await Problem(await C(Sara).PostAsJsonAsync($"{Att}/{id}/decline", new { reason = "no" }), (HttpStatusCode)422)));
            await Problem(await C(Sara).PostAsJsonAsync($"{Att}/{id}/decline", new { reason = "Clause 3.4 conflicts with tools my team needs" }), HttpStatusCode.NoContent);
            await Expect(1, $"SELECT count(*) FROM att.attestation WHERE id = '{id}' AND status = 'declined' AND decline_reason LIKE 'Clause 3.4%'");
            await Expect(1, $"SELECT count(*) FROM att.disciplinary_case WHERE attestation_id = '{id}' AND trigger = 'declined'");
            await DispatchAsync();
            await Expect(1, $"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Att.Declined' AND payload->>'attestationId' = '{id}'");
            // The webhook channel needs https.
            var bad = await Problem(await C(Reem).PutAsJsonAsync($"{Att}/disciplinary/POL", new { enabled = true, thresholdDays = 30, channel = "webhook", webhookUrl = "http://hr.example/hook" }), (HttpStatusCode)422);
            Assert.Equal("webhook_url_invalid", Code(bad));
            // Only people who configure document types may change it.
            await Problem(await C(Sara).PutAsJsonAsync($"{Att}/disciplinary/POL", new { enabled = false, thresholdDays = 30, channel = "notification" }), HttpStatusCode.Forbidden);
        }
        finally
        {
            var now = await Json(await C(Reem).GetAsync($"{Att}/disciplinary/POL"));
            await Json(await C(Reem).PutAsJsonAsync($"{Att}/disciplinary/POL", new { enabled = false, thresholdDays = 30, channel = "notification", version = now.GetProperty("version").GetInt64() }));
        }
    }

    [Fact]
    public async Task Webhook_secret_is_stored_encrypted_and_still_signs_the_hr_case()
    {
        var secret = $"hr-hook-{Guid.NewGuid():N}";
        var url = $"https://hr.example/hooks/{Guid.NewGuid():N}";
        var (_, docId, v1) = await ApprovedAsync("Attestation Webhook Policy");
        await PublishAsync(v1, [Unit("FIN")]);
        var id = (await PanelAsync(docId)).GetProperty("id").GetGuid();
        var before = await Json(await C(Reem).GetAsync($"{Att}/disciplinary/POL"));
        var saved = await Json(await C(Reem).PutAsJsonAsync($"{Att}/disciplinary/POL", new
        {
            enabled = true, thresholdDays = 30, channel = "webhook", webhookUrl = url, webhookSecret = secret,
            version = before.GetProperty("version").GetInt64() == 0 ? (long?)null : before.GetProperty("version").GetInt64(),
        }));
        try
        {
            // The API only says a secret exists; the table holds no readable copy of it.
            Assert.True(saved.GetProperty("hasSecret").GetBoolean());
            Assert.DoesNotContain(secret, saved.GetRawText());
            await Expect(1, "SELECT count(*) FROM att.disciplinary_setting WHERE type_code = 'POL' AND length(webhook_secret_enc) > 16");
            await Expect(0, $"SELECT count(*) FROM att.disciplinary_setting s WHERE s::text LIKE '%{secret}%' OR encode(s.webhook_secret_enc, 'escape') LIKE '%{secret}%'");
            await Expect(0, $"SELECT count(*) FROM kernel.audit_event a WHERE a::text LIKE '%{secret}%'");

            await Problem(await C(Sara).PostAsJsonAsync($"{Att}/{id}/decline", new { reason = "Clause 3.4 conflicts with tools my team needs" }), HttpStatusCode.NoContent);
            await DispatchAsync();
            var hook = Assert.Single(f.Webhooks.Items, r => r.Url == url);
            Assert.Equal($"sha256={DisciplinaryWebhookJob.Sign(secret, hook.Body)}", hook.Headers["X-Epms-Signature"]);
            Assert.Contains(id.ToString(), hook.Body);
            Assert.DoesNotContain(secret, hook.Body);
            await Expect(1, $"SELECT count(*) FROM att.disciplinary_case WHERE attestation_id = '{id}' AND status = 'sent'");
        }
        finally
        {
            var now = await Json(await C(Reem).GetAsync($"{Att}/disciplinary/POL"));
            await Json(await C(Reem).PutAsJsonAsync($"{Att}/disciplinary/POL", new { enabled = false, thresholdDays = 30, channel = "notification", version = now.GetProperty("version").GetInt64() }));
        }
    }

    // ── Joiners, leavers and retired documents ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_joiner_gets_the_rolling_campaign_and_a_leaver_or_a_retired_document_cancels_open_requests_but_keeps_them()
    {
        // US-08: HR provisions a new Finance employee; the rolling "New Joiner Essentials" campaign assigns its published documents.
        var email = $"att.joiner.{Guid.NewGuid():N}@nour.example";
        Guid joiner;
        await using (var scope = await f.TenantScope(f.Nour))
        {
            var sp = scope.ServiceProvider;
            joiner = await sp.GetRequiredService<Epms.Kernel.Data.IUnitOfWork>().ExecuteAsync(c => sp.GetRequiredService<Epms.Modules.Iam.Contracts.IUserProvisioning>().UpsertAsync(
                new Epms.Modules.Iam.Contracts.ProvisionedUser(email, "Att Joiner", null, null, "FIN", "Finance", "المالية", null, "Accountant", null, "employee", "hr"), c)
                .ContinueWith(t => t.Result.UserId, c), default);
        }
        await DispatchAsync();
        var rolling = await GuidAsync("SELECT id FROM att.campaign WHERE kind = 'rolling' AND status = 'active' ORDER BY starts_on LIMIT 1");
        var publishedItems = await Count($"SELECT count(*) FROM att.campaign_item i JOIN lib.document d ON d.id = i.document_id WHERE i.campaign_id = '{rolling}' AND d.status = 'published'");
        Assert.True(publishedItems > 0);
        await ExpectEventually(publishedItems, $"SELECT count(*) FROM att.attestation WHERE user_id = '{joiner}' AND campaign_id = '{rolling}' AND status IN ('assigned','in_progress','overdue')");
        // Their due date is the campaign's onboarding window (14 working days, so at least 14 calendar days out).
        await Expect(0, $"SELECT count(*) FROM att.attestation WHERE user_id = '{joiner}' AND campaign_id = '{rolling}' AND due_at < now() + interval '14 days'");

        // US-15 leaver: every open request is cancelled with the reason and kept.
        var rows = await Count($"SELECT count(*) FROM att.attestation WHERE user_id = '{joiner}'");
        var open = await Count($"SELECT count(*) FROM att.attestation WHERE user_id = '{joiner}' AND status IN ('assigned','in_progress','overdue')");
        Assert.True(open >= publishedItems);
        await using (var scope = await f.TenantScope(f.Nour))
        {
            var sp = scope.ServiceProvider;
            await sp.GetRequiredService<Epms.Kernel.Data.IUnitOfWork>().ExecuteAsync(c => sp.GetRequiredService<Epms.Modules.Iam.Contracts.IUserProvisioning>().DeactivateAsync(joiner, "left", c), default);
        }
        await DispatchAsync();
        await ExpectEventually(open, $"SELECT count(*) FROM att.attestation WHERE user_id = '{joiner}' AND status = 'cancelled' AND cancel_reason = 'user_left' AND cancelled_at IS NOT NULL");
        await Expect(rows, $"SELECT count(*) FROM att.attestation WHERE user_id = '{joiner}'");

        // US-15 retired document: open requests are cancelled with the reason; completed ones stay completed.
        var (_, docId, v1) = await ApprovedAsync("Attestation Retire Policy");
        await PublishAsync(v1, [Unit("LEG")]);
        await DispatchAsync();
        var opened = await Count($"SELECT count(*) FROM att.attestation WHERE document_id = '{docId}' AND status IN ('assigned','in_progress','overdue')");
        Assert.True(opened > 0);
        await ExecSuperAsync($"UPDATE att.attestation SET status = 'completed', completed_at = now() WHERE id = (SELECT id FROM att.attestation WHERE document_id = '{docId}' ORDER BY id LIMIT 1)");
        var retire = await Json(await C(Reem).PostAsJsonAsync($"/api/v1/pub/documents/{docId}/retire", new { reason = "Replaced by a newer policy" }));
        (await C(Reem).PostAsync($"/api/v1/pub/dev/retirements/{retire.GetProperty("retirementId").GetGuid()}/expire", null)).EnsureSuccessStatusCode();
        await DispatchAsync();
        await ExpectEventually(opened - 1, $"SELECT count(*) FROM att.attestation WHERE document_id = '{docId}' AND status = 'cancelled' AND cancel_reason = 'document_retired'");
        await Expect(1, $"SELECT count(*) FROM att.attestation WHERE document_id = '{docId}' AND status = 'completed'");
        await Expect(0, $"SELECT count(*) FROM att.attestation WHERE document_id = '{docId}' AND status IN ('assigned','in_progress','overdue')");
    }

    // ── Sweep ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_sweep_marks_overdue_sends_reminders_and_escalates_once()
    {
        var (_, docId, v1) = await ApprovedAsync("Attestation Sweep Policy");
        await PublishAsync(v1, [Unit("FIN")]);
        var id = (await PanelAsync(docId)).GetProperty("id").GetGuid();
        // Due 15 days ago: past the manager (+7) and department head (+14) escalations.
        var r = await Json(await C(Reem).PostAsync($"{Att}/dev/sweep?attestation={id}&days=29", null));
        Assert.True(r.GetProperty("markedOverdue").GetInt32() >= 1);
        await Expect(1, $"SELECT count(*) FROM att.attestation WHERE id = '{id}' AND status = 'overdue'");
        var logged = await Count($"SELECT count(*) FROM att.reminder_log WHERE attestation_id = '{id}'");
        Assert.True(logged >= 3, $"logged {logged}");
        await Expect(1, $"SELECT count(*) FROM att.reminder_log WHERE attestation_id = '{id}' AND kind = 'esc_manager'");
        await Expect(1, $"SELECT count(*) FROM att.reminder_log WHERE attestation_id = '{id}' AND kind = 'esc_head'");
        // A second run sends nothing new for this request.
        await Json(await C(Reem).PostAsync($"{Att}/dev/sweep", null));
        await Expect(logged, $"SELECT count(*) FROM att.reminder_log WHERE attestation_id = '{id}'");
        // Overdue requests can still be acknowledged (late).
        var p = await PanelAsync(docId);
        Assert.True(p.GetProperty("overdue").GetBoolean());
    }

    // ── Team ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_manager_sees_and_reminds_only_the_reporting_line()
    {
        var team = await Json(await C(Khalid).GetAsync($"{Att}/team?size=200"));
        var people = team.GetProperty("kpis").GetProperty("people").GetInt32();
        Assert.True(people > 100);
        var ids = team.GetProperty("members").EnumerateArray().Select(m => m.GetProperty("id").GetGuid()).ToList();
        var sara = await UserIdAsync(SaraEmail);
        Assert.Contains(sara, ids);
        var reem = await UserIdAsync("reem.aldosari@nour.example");
        Assert.DoesNotContain(reem, ids);
        await Json(await C(Khalid).GetAsync($"{Att}/team/users/{sara}"));
        await Problem(await C(Khalid).GetAsync($"{Att}/team/users/{reem}"), HttpStatusCode.NotFound);
        await Problem(await C(Khalid).PostAsJsonAsync($"{Att}/team/remind", new { userIds = new[] { reem } }), HttpStatusCode.NotFound);
        Assert.Equal("note_too_long", Code(await Problem(await C(Khalid).PostAsJsonAsync($"{Att}/team/remind", new { userIds = new[] { sara }, note = new string('x', 501) }), (HttpStatusCode)422)));
        var sent = await Json(await C(Khalid).PostAsJsonAsync($"{Att}/team/remind", new { userIds = new[] { sara }, note = "Please finish before the audit." }));
        Assert.Equal(1, sent.GetProperty("sent").GetInt32());
        // An employee has no team view.
        await Problem(await C(Sara).GetAsync($"{Att}/team"), HttpStatusCode.Forbidden);
    }

    // ── Campaigns ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Campaigns_need_mass_confirmation_and_show_live_progress()
    {
        var hr = await DocIdAsync("POL-PR-0002"); // in no open campaign
        var due = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10);
        var mass = await Problem(await C(Reem).PostAsJsonAsync($"{Att}/campaigns", new { nameEn = "Everyone refresher", documentIds = new[] { hr }, audience = new[] { Everyone }, kind = "fixed", dueOn = due }), (HttpStatusCode)422);
        Assert.Equal("mass_confirmation_required", Code(mass));
        var count = int.Parse(mass.GetProperty("errors").GetProperty("count")[0].GetString()!);
        Assert.True(count > 2000);

        var notEligible = await Problem(await C(Reem).PostAsJsonAsync($"{Att}/campaigns", new { nameEn = "Bad docs", documentIds = new[] { Guid.NewGuid() }, audience = new[] { Unit("FIN") }, kind = "fixed", dueOn = due }), (HttpStatusCode)422);
        Assert.Equal("validation_failed", Code(notEligible));
        Assert.Equal("document_not_eligible", notEligible.GetProperty("errors").GetProperty("documentIds")[0].GetString());

        // Sara's POL-LG-0004 request is already chased by the seeded Code of Conduct campaign: nothing to assign, nothing created.
        // (A person, not a unit: other tests add joiners to units, and joiners get requests outside any campaign. Not POL-HR-0003:
        // AutTests puts it under revision, which makes it ineligible.)
        var coc = await DocIdAsync("POL-LG-0004");
        var saraOnly = new { mode = "include", attr = "user", values = new[] { (await UserIdAsync(SaraEmail)).ToString() } };
        var before = await Count("SELECT count(*) FROM att.campaign");
        Assert.Equal("campaign_nothing_to_assign", Code(await Problem(await C(Reem).PostAsJsonAsync($"{Att}/campaigns", new { nameEn = "Empty refresher", documentIds = new[] { coc }, audience = new[] { saraOnly }, kind = "fixed", dueOn = due }), (HttpStatusCode)422)));
        await Expect(before, "SELECT count(*) FROM att.campaign");

        var created = await Json(await C(Reem).PostAsJsonAsync($"{Att}/campaigns", new { nameEn = "Finance Q1 refresher", nameAr = "تحديث المالية", documentIds = new[] { hr }, audience = new[] { Unit("FIN") }, kind = "fixed", dueOn = due }));
        var id = created.GetProperty("id").GetGuid();
        await Expect(1, $"SELECT count(*) FROM kernel.audit_event WHERE action = 'att.campaign.launched' AND object_id = '{id}'");
        var detail = await Json(await C(Reem).GetAsync($"{Att}/campaigns/{id}"));
        var funnel = detail.GetProperty("funnel");
        // Funnel counts equal the rows (M10-US-07): assigned = rows of the campaign, opened = opened_at set, acknowledged = completed.
        // People who already completed the document, or whose open request belongs to another campaign, are not asked again.
        var rows = await Count($"SELECT count(*) FROM att.attestation WHERE campaign_id = '{id}'");
        Assert.True(rows > 0);
        Assert.Equal(rows, funnel.GetProperty("assigned").GetInt32());
        Assert.Equal(await Count($"SELECT count(*) FROM att.attestation WHERE campaign_id = '{id}' AND opened_at IS NOT NULL"), funnel.GetProperty("opened").GetInt32());
        Assert.Equal(await Count($"SELECT count(*) FROM att.attestation WHERE campaign_id = '{id}' AND status = 'completed'"), funnel.GetProperty("acknowledged").GetInt32());
        await Expect(0, $"SELECT count(*) FROM att.attestation a WHERE a.document_id = '{hr}' AND a.status IN ('assigned','in_progress','overdue') AND a.campaign_id IS NULL AND a.user_id IN (SELECT user_id FROM att.attestation WHERE campaign_id = '{id}')");
        Assert.True(detail.GetProperty("nonCompletersTotal").GetInt32() > 0);
        var reminded = await Json(await C(Reem).PostAsync($"{Att}/campaigns/{id}/remind", null));
        Assert.True(reminded.GetProperty("sent").GetInt32() > 0);
        // Escalation: one notification per line manager (naming their people), not one per person; every open request is logged.
        var escalated = await Json(await C(Reem).PostAsync($"{Att}/campaigns/{id}/escalate", null));
        Assert.True(escalated.GetProperty("sent").GetInt32() > 0);
        await DispatchAsync();
        var managers = await Count($"SELECT count(DISTINCT u.manager_id) FROM att.attestation a JOIN iam.\"user\" u ON u.id = a.user_id WHERE a.campaign_id = '{id}' AND a.status IN ('assigned','in_progress','overdue') AND u.manager_id IS NOT NULL");
        Assert.True(managers > 0);
        await ExpectEventually(managers, $"SELECT count(*) FROM ntf.notification WHERE event_key = 'campaign.escalation' AND object_id = '{id}'");
        await Expect(0, $"SELECT count(*) FROM att.attestation WHERE campaign_id = '{id}' AND status IN ('assigned','in_progress','overdue') AND escalation_level < 1 AND user_id IN (SELECT id FROM iam.\"user\" WHERE manager_id IS NOT NULL)");
        // Sara's existing open request for POL-PR-0002 is attached to the campaign, not duplicated.
        var sara = await UserIdAsync(SaraEmail);
        await Expect(1, $"SELECT count(*) FROM att.attestation WHERE user_id = '{sara}' AND document_id = '{hr}' AND status IN ('assigned','in_progress','overdue')");
        await Expect(1, $"SELECT count(*) FROM att.attestation WHERE user_id = '{sara}' AND document_id = '{hr}' AND campaign_id = '{id}'");
        // Without the permission: 403.
        await Problem(await C(Sara).PostAsJsonAsync($"{Att}/campaigns", new { nameEn = "Nope", documentIds = new[] { hr }, audience = new[] { Unit("FIN") }, kind = "fixed", dueOn = due }), HttpStatusCode.Forbidden);
    }

    // ── Evidence, offline, isolation ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Evidence_export_respects_scope_and_guards_the_csv()
    {
        var sara = await UserIdAsync(SaraEmail);
        await Problem(await C(Sara).GetAsync($"{Att}/export?scope=document&id=POL-IT-0012&format=csv"), HttpStatusCode.Forbidden);
        await Problem(await C(Khalid).GetAsync($"{Att}/export?scope=document&id=POL-IT-0012&format=csv"), HttpStatusCode.Forbidden);
        var own = await C(Sara).GetAsync($"{Att}/export?scope=user&id={sara}&format=csv");
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        var bytes = await own.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "UTF-8 BOM");
        var csv = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.Contains("POL-FN-0005", csv);
        Assert.DoesNotContain("\n=", csv);

        var org = await C(Omar).GetAsync($"{Att}/export?scope=document&id=POL-IT-0012&format=csv");
        Assert.Equal(HttpStatusCode.OK, org.StatusCode);
        var lines = (await org.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.True(lines.Length > 2000);
        await Expect(1, $"SELECT count(*) FROM kernel.audit_event WHERE action = 'att.evidence.exported' AND object_id = 'document:POL-IT-0012'");
        Assert.Equal("scope_invalid", Code(await Problem(await C(Omar).GetAsync($"{Att}/export?scope=planet&id=x"), (HttpStatusCode)422)));
    }

    [Fact]
    public async Task Offline_records_need_clean_evidence_and_are_importable()
    {
        var sara = await UserIdAsync(SaraEmail);
        var doc = await DocIdAsync("POL-LG-0004");
        var p = await Problem(await C(Reem).PostAsJsonAsync($"{Att}/offline", new { userId = sara, documentId = doc, language = "en", signedOn = DateOnly.FromDateTime(DateTime.UtcNow) }), (HttpStatusCode)422);
        Assert.Equal("evidence_required", Code(p));
        var future = await Problem(await C(Reem).PostAsJsonAsync($"{Att}/offline", new { userId = sara, documentId = doc, language = "en", signedOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3), evidenceFileId = Guid.NewGuid() }), (HttpStatusCode)422);
        Assert.Contains(Code(future), new[] { "signed_on_future", "evidence_not_clean" });
        await Problem(await C(Sara).PostAsJsonAsync($"{Att}/offline", new { userId = sara, documentId = doc, language = "en", signedOn = DateOnly.FromDateTime(DateTime.UtcNow) }), HttpStatusCode.Forbidden);
        // The offline importer is listed (SDC-24).
        var importers = await Json(await C(Reem).GetAsync("/api/v1/kernel/importers"));
        Assert.Contains(importers.EnumerateArray(), i => i.GetProperty("key").GetString() == "att.offline");
    }

    [Fact]
    public async Task Rows_are_isolated_per_tenant()
    {
        var nour = await Count("SELECT count(*) FROM att.attestation");
        Assert.True(nour > 10_000);
        var other = await f.ScalarAsync("SELECT count(*) FROM att.attestation", f.TestB.Id, f.AppConnectionString);
        Assert.Equal(0, other);
        Assert.Equal(0, await f.ScalarAsync($"SELECT count(*) FROM att.campaign WHERE tenant_id = '{f.Nour.Id}'", f.TestB.Id, f.AppConnectionString));
    }
}
