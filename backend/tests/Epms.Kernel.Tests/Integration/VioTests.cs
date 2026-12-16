using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Epms.Kernel.Events;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M16 integration on the Nour seed: anonymity end to end (case row, audit, outbox, logs, notifications), the named reporter's list,
/// case-team isolation in the API and in Postgres RLS (a mis-granted permission still sees nothing), audited reads, private team notes,
/// the public follow-up (key session, CSRF, attempt limit, cross-tenant keys) and the status flow.
/// </summary>
[Collection("epms")]
public sealed class VioTests(EpmsFixture f)
{
    private const string Sara = "u01", Omar = "u06", Lina = "u07", Majed = "u08", Admin = "u09", Haya = "u35";
    private const string Api = "/api/v1/violations", Public = "/api/v1/public/speak-up";

    private HttpClient C(string user, string? extraPermissions = null)
    {
        var c = f.Client(user: user, lang: "en");
        if (extraPermissions is not null) c.DefaultRequestHeaders.Add("X-Dev-Permissions", extraPermissions);
        return c;
    }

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

    private Task<long> Count(string sql) => f.ScalarAsync(sql, f.Nour.Id);

    /// <summary>Delivers outbox messages and runs the jobs they start (notifications are raised from the outbox).</summary>
    private async Task DispatchAsync()
    {
        var dispatcher = ActivatorUtilities.CreateInstance<OutboxDispatcher>(f.Services);
        for (var i = 0; i < 4; i++)
        {
            while (await dispatcher.DispatchTenantAsync(f.Nour.Id, default) > 0) { }
            await f.DrainJobsAsync();
        }
    }

    private async Task<string> UserIdAsync(string user) => (await Json(await C(user).GetAsync("/api/v1/me"))).GetProperty("userId").GetString()!;

    private async Task<string> CategoryAsync(string key = "data_misuse") =>
        (await Json(await C(Sara).GetAsync($"{Api}/categories"))).GetProperty("items").EnumerateArray().First(c => c.GetProperty("key").GetString() == key)
            .GetProperty("id").GetString()!;

    private static HttpRequestMessage Post(string url, object body)
    {
        var m = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        m.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        return m;
    }

    private async Task<JsonElement> ReportAsync(string user, bool anonymous, string description)
    {
        var r = await C(user).SendAsync(Post($"{Api}/reports", new { anonymous, categoryId = await CategoryAsync(), description }));
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return await Json(r);
    }

    /// <summary>The staff reference of the case behind a key (read as the case lead, who is on every new case's intake team).</summary>
    private async Task<string> RefOfAsync(string key)
    {
        var hint = key[^2..];
        var rows = (await Json(await C(Majed).GetAsync($"{Api}/cases"))).GetProperty("items").EnumerateArray().ToList();
        return rows.Where(c => c.GetProperty("key").GetString()!.EndsWith(hint, StringComparison.Ordinal))
            .OrderByDescending(c => c.GetProperty("openedAt").GetDateTimeOffset()).First().GetProperty("ref").GetString()!;
    }

    /// <summary>A public client with a follow-up session for the key; returns the client and the CSRF token from its cookie twin.</summary>
    private async Task<(HttpClient Client, string Csrf)> SessionAsync(string key, string tenant = "nour")
    {
        var c = f.Client(tenant: tenant, user: null, lang: "en");
        var r = await c.PostAsJsonAsync($"{Public}/session", new { key });
        Assert.True(r.StatusCode == HttpStatusCode.NoContent, $"{(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}");
        var csrf = r.Headers.GetValues("Set-Cookie").Select(v => v.Split(';')[0]).First(v => v.StartsWith("epms_speakup_csrf=", StringComparison.Ordinal))["epms_speakup_csrf=".Length..];
        return (c, csrf);
    }

    [Fact]
    public async Task New_cases_appear_in_the_investigators_my_tasks()
    {
        // G-M16-4: a new case is a "Cases" task for the intake team (case lead), never for the reporter; no case text in the feed.
        var marker = $"task-marker-{Guid.NewGuid():N}";
        var receipt = await ReportAsync(Sara, false, $"Shared passwords on the team wiki {marker}");
        var reference = await RefOfAsync(receipt.GetProperty("key").GetString()!);
        var feed = await Json(await C(Majed).GetAsync("/api/v1/prt/tasks"));
        var item = feed.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("code").GetString() == reference);
        Assert.Equal("case", item.GetProperty("type").GetString());
        Assert.Equal($"/cases/{reference}", item.GetProperty("href").GetString());
        Assert.DoesNotContain(marker, feed.GetRawText());
        var sara = await Json(await C(Sara).GetAsync("/api/v1/prt/tasks"));
        Assert.DoesNotContain(sara.GetProperty("items").EnumerateArray(), i => i.GetProperty("type").GetString() == "case");
    }

    [Fact]
    public async Task Anonymous_report_keeps_no_identity_anywhere()
    {
        var sara = await UserIdAsync(Sara);
        var marker = $"anon-marker-{Guid.NewGuid():N}";
        var receipt = await ReportAsync(Sara, true, $"Files copied to USB {marker}");
        var key = receipt.GetProperty("key").GetString()!;
        Assert.Matches(@"^VC-[0-9A-Z]{4}-[0-9A-Z]{4}$", key);
        Assert.True(receipt.GetProperty("anonymous").GetBoolean());
        await DispatchAsync();

        // The case row: no reporter, no clear key, the description encrypted (the marker is not readable in the table), time rounded to the hour.
        var caseId = $"(SELECT id FROM vio.\"case\" WHERE key_hint = '{key[^2..]}' AND anonymous ORDER BY opened_at DESC LIMIT 1)";
        Assert.Equal(1, await Count($"SELECT count(*) FROM vio.\"case\" WHERE id = {caseId} AND reporter_id IS NULL AND key_clear IS NULL"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM vio.\"case\" WHERE id = {caseId} AND date_trunc('hour', opened_at) = opened_at"));
        Assert.Equal(0, await Count($"SELECT count(*) FROM vio.\"case\" c WHERE c::text LIKE '%{marker}%'"));

        // Audit: anonymous actor, no IP or user agent. Outbox, notifications and logs carry neither Sara nor the text nor the key.
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'case.created' AND object_id = {caseId}::text AND actor_type = 'anonymous' AND actor_id IS NULL AND ip IS NULL AND user_agent IS NULL"));
        Assert.Equal(0, await Count($"SELECT count(*) FROM kernel.audit_event a WHERE a.object_id = {caseId}::text AND (a::text LIKE '%{sara}%' OR a::text LIKE '%{marker}%')"));
        Assert.Equal(0, await Count($"SELECT count(*) FROM kernel.outbox_message o WHERE o.type LIKE 'Vio.%' AND (o.payload::text LIKE '%{sara}%' OR o.payload::text LIKE '%{marker}%')"));
        Assert.Equal(0, await Count($"SELECT count(*) FROM ntf.notification n WHERE n::text LIKE '%{marker}%' OR n::text LIKE '%{key}%'"));
        // The intake team is told a report arrived (by staff reference only).
        var received = $"SELECT count(*) FROM ntf.notification WHERE event_key = 'violation.received' AND object_id = (SELECT ref FROM vio.\"case\" WHERE id = {caseId})";
        for (var i = 0; i < 20 && await Count(received) == 0; i++) { await DispatchAsync(); await Task.Delay(500); }
        Assert.True(await Count(received) >= 1);
        Assert.DoesNotContain(f.Logs.Events, e => e.Json.Contains(marker, StringComparison.Ordinal) || e.Json.Contains(key, StringComparison.Ordinal));
        Assert.DoesNotContain(f.Logs.Events, e => e.Json.Contains("/violations/reports", StringComparison.Ordinal) && e.Json.Contains(sara, StringComparison.Ordinal));

        // Not in Sara's list: anonymous reports are never linked to her.
        var mine = (await Json(await C(Sara).GetAsync($"{Api}/my-reports"))).GetProperty("items").EnumerateArray().Select(r => r.GetProperty("key").GetString()).ToList();
        Assert.DoesNotContain(key, mine);
    }

    [Fact]
    public async Task Named_report_is_listed_for_its_reporter_only()
    {
        var receipt = await ReportAsync(Sara, false, "Named report for the list test");
        var key = receipt.GetProperty("key").GetString()!;
        Assert.False(receipt.GetProperty("anonymous").GetBoolean());
        Assert.Contains((await Json(await C(Sara).GetAsync($"{Api}/my-reports"))).GetProperty("items").EnumerateArray(), r => r.GetProperty("key").GetString() == key);
        Assert.DoesNotContain((await Json(await C(Omar).GetAsync($"{Api}/my-reports"))).GetProperty("items").EnumerateArray(), r => r.GetProperty("key").GetString() == key);
        // The lead sees the reporter's name; a named report keeps its reporter id.
        var detail = await Json(await C(Majed).GetAsync($"{Api}/cases/{await RefOfAsync(key)}"));
        Assert.False(detail.GetProperty("anonymous").GetBoolean());
        Assert.False(string.IsNullOrEmpty(detail.GetProperty("reporterName").GetString()));
    }

    [Fact]
    public async Task Report_validation_and_permission()
    {
        var bad = await Problem(await C(Sara).SendAsync(Post($"{Api}/reports", new { anonymous = true, categoryId = (string?)null, description = "" })), HttpStatusCode.BadRequest);
        // Field errors are codes the page translates (G-M16-2), never English sentences.
        Assert.Equal("description_required", bad.GetProperty("errors").GetProperty("description")[0].GetString());
        Assert.Equal("category_required", bad.GetProperty("errors").GetProperty("categoryId")[0].GetString());
        // The auditor has no vio.report.
        await Problem(await C(Lina).SendAsync(Post($"{Api}/reports", new { anonymous = true, categoryId = await CategoryAsync(), description = "x" })), HttpStatusCode.Forbidden);
        // Case screens need vio.manage_cases.
        await Problem(await C(Omar).GetAsync($"{Api}/cases"), HttpStatusCode.Forbidden);
        // The tenant administrator opens speak-up settings (config.org) but never a case.
        await Json(await C(Admin).GetAsync($"{Api}/settings"));
        await Problem(await C(Admin).GetAsync($"{Api}/cases"), HttpStatusCode.Forbidden);
        await Problem(await C(Omar).GetAsync($"{Api}/settings"), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Mis_granted_permission_still_sees_no_cases_and_reads_are_audited()
    {
        var key = (await ReportAsync(Sara, true, "Case for the isolation test")).GetProperty("key").GetString()!;
        var reference = await RefOfAsync(key);

        // Omar gets vio.manage_cases by mistake: the list is empty and the case is a 404, because the database returns team rows only.
        var omar = C(Omar, "vio.manage_cases");
        Assert.Empty((await Json(await omar.GetAsync($"{Api}/cases"))).GetProperty("items").EnumerateArray());
        await Problem(await omar.GetAsync($"{Api}/cases/{reference}"), HttpStatusCode.NotFound);
        Assert.Equal(0, (await Json(await omar.GetAsync($"{Api}/cases/kpis"))).GetProperty("total").GetInt32());

        // The lead's read is audited each time.
        var reads = $"SELECT count(*) FROM kernel.audit_event WHERE action = 'case.read' AND object_id = (SELECT id::text FROM vio.\"case\" WHERE ref = '{reference}')";
        var before = await Count(reads);
        await Json(await C(Majed).GetAsync($"{Api}/cases/{reference}"));
        Assert.Equal(before + 1, await Count(reads));

        // Adding Haya opens the case to her; removing her closes it again on the next request.
        var haya = await UserIdAsync(Haya);
        await Problem(await C(Haya).GetAsync($"{Api}/cases/{reference}"), HttpStatusCode.NotFound);
        Assert.True((await C(Majed).SendAsync(Post($"{Api}/cases/{reference}/members", new { userId = haya, role = "member" }))).IsSuccessStatusCode);
        await Json(await C(Haya).GetAsync($"{Api}/cases/{reference}"));
        Assert.True((await C(Majed).DeleteAsync($"{Api}/cases/{reference}/members/{haya}")).IsSuccessStatusCode);
        await Problem(await C(Haya).GetAsync($"{Api}/cases/{reference}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Postgres_rls_returns_only_team_cases()
    {
        var majed = await UserIdAsync(Majed);
        var omar = await UserIdAsync(Omar);
        await using var conn = new NpgsqlConnection(f.AppConnectionString);
        await conn.OpenAsync();
        async Task<long> CasesAs(string? user, string? cases)
        {
            await using var tx = await conn.BeginTransactionAsync();
            await using (var set = new NpgsqlCommand("SELECT set_config('app.tenant_id', $1, true), set_config('app.vio_user', $2, true), set_config('app.vio_cases', $3, true)", conn, tx))
            {
                set.Parameters.Add(new NpgsqlParameter { Value = f.Nour.Id.ToString() });
                set.Parameters.Add(new NpgsqlParameter { Value = user ?? "" });
                set.Parameters.Add(new NpgsqlParameter { Value = cases ?? "" });
                await set.ExecuteNonQueryAsync();
            }
            await using var cmd = new NpgsqlCommand("SELECT count(*) FROM vio.\"case\"", conn, tx);
            var n = Convert.ToInt64(await cmd.ExecuteScalarAsync());
            await tx.RollbackAsync();
            return n;
        }
        string MajedCases()
        {
            using var c = new NpgsqlConnection(f.SuperConnectionString);
            c.Open();
            using var cmd = new NpgsqlCommand($"SELECT string_agg(case_id::text, ',') FROM vio.case_member WHERE user_id = '{majed}'", c);
            return cmd.ExecuteScalar() as string ?? "";
        }

        Assert.Equal(0, await CasesAs(null, null));            // no vio context: nothing at all
        Assert.Equal(0, await CasesAs(omar, null));             // a user with no team rows and no named reports
        Assert.True(await CasesAs(majed, MajedCases()) > 0);    // the lead's team cases
        // A member's rows of the case_member table are visible only for themselves, so a forged case list for Omar's rows is empty.
        Assert.Equal(0, await Count($"SELECT count(*) FROM vio.case_member WHERE user_id = '{omar}'"));
    }

    /// <summary>Begins, sends and completes an in-app channel upload, then runs the scan job; returns the file id.</summary>
    private async Task<(HttpStatusCode Status, Guid Id)> UploadAsync(string user, string name, byte[] content, string? purpose = null)
    {
        var c = C(user);
        var begin = await c.PostAsJsonAsync($"{Api}/uploads", new { name, contentType = "application/octet-stream", size = content.Length, purpose });
        if (!begin.IsSuccessStatusCode) return (begin.StatusCode, Guid.Empty);
        var t = await Json(begin);
        var id = t.GetProperty("fileId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsync(t.GetProperty("uploadUrl").GetString(), new ByteArrayContent(content))).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await c.PostAsync($"{Api}/uploads/{id}/complete", null)).StatusCode);
        await f.DrainJobsAsync();
        return (HttpStatusCode.OK, id);
    }

    [Fact]
    public async Task Team_evidence_is_kept_intact_and_never_mixes_with_reporter_uploads()
    {
        var receipt = await ReportAsync(Sara, false, $"Team evidence probe {Guid.NewGuid():N}");
        var reference = await RefOfAsync(receipt.GetProperty("key").GetString()!);
        var heic = Unit.IdentifyingFiles.Heic();

        // Only case managers may upload team evidence; theirs is not limited to cleanable formats.
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(Sara, "x.heic", heic, "team")).Status);
        var (_, team) = await UploadAsync(Majed, "site-visit.heic", heic, "team");
        Assert.Equal("clean", (await Json(await C(Majed).GetAsync($"{Api}/uploads/{team}"))).GetProperty("status").GetString());

        // The same photo from a reporter is refused: it may still carry the reporter's location.
        var (_, fromReporter) = await UploadAsync(Sara, "IMG_0044.heic", heic);
        var state = await Json(await C(Sara).GetAsync($"{Api}/uploads/{fromReporter}"));
        Assert.Equal(("rejected", "metadata_not_removable"), (state.GetProperty("status").GetString(), state.GetProperty("rejectReason").GetString()));

        // A reporter upload can't be passed off as team evidence, nor the other way round.
        var (_, reporterJpeg) = await UploadAsync(Sara, "IMG_0042.jpg", Unit.IdentifyingFiles.Jpeg(true));
        await Problem(await C(Majed).PostAsJsonAsync($"{Api}/cases/{reference}/evidence", new { fileIds = new[] { reporterJpeg } }), HttpStatusCode.BadRequest);
        await Problem(await C(Sara).SendAsync(Post($"{Api}/reports", new { anonymous = false, categoryId = await CategoryAsync(), description = "x team file", evidenceFileIds = new[] { team } })), HttpStatusCode.BadRequest);

        (await C(Majed).PostAsJsonAsync($"{Api}/cases/{reference}/evidence", new { fileIds = new[] { team } })).EnsureSuccessStatusCode();
        await DispatchAsync();
    }

    [Fact]
    public async Task Follow_up_shows_messages_but_never_team_notes()
    {
        var key = (await ReportAsync(Sara, true, "Case for the follow-up test")).GetProperty("key").GetString()!;
        var reference = await RefOfAsync(key);
        var note = $"private-note-{Guid.NewGuid():N}";
        var message = $"team-message-{Guid.NewGuid():N}";
        Assert.True((await C(Majed).SendAsync(Post($"{Api}/cases/{reference}/notes", new { body = note }))).IsSuccessStatusCode);
        Assert.True((await C(Majed).SendAsync(Post($"{Api}/cases/{reference}/messages", new { body = message }))).IsSuccessStatusCode);

        // The key opens the case in any case (lower case, no dashes are fine); notes never appear, messages do.
        var (pub, csrf) = await SessionAsync(key.ToLowerInvariant());
        var body = await (await pub.GetAsync($"{Public}/case")).Content.ReadAsStringAsync();
        Assert.Contains(message, body);
        Assert.DoesNotContain(note, body);
        Assert.DoesNotContain(reference, body);

        // Replies need the CSRF twin of the session cookie.
        await Problem(await pub.PostAsJsonAsync($"{Public}/case/messages", new { body = "no csrf" }), HttpStatusCode.Forbidden);
        var reply = new HttpRequestMessage(HttpMethod.Post, $"{Public}/case/messages") { Content = JsonContent.Create(new { body = "Reporter reply" }) };
        reply.Headers.Add("X-SpeakUp-CSRF", csrf);
        Assert.Equal(HttpStatusCode.NoContent, (await pub.SendAsync(reply)).StatusCode);
        var thread = (await Json(await C(Majed).GetAsync($"{Api}/cases/{reference}"))).GetProperty("messages").EnumerateArray().ToList();
        Assert.Contains(thread, m => m.GetProperty("side").GetString() == "reporter" && m.GetProperty("body").GetString() == "Reporter reply");
        // The reporter's time is rounded to the hour, yet the thread keeps the real order: the reply comes after the team's question.
        Assert.Equal("Reporter reply", thread[^1].GetProperty("body").GetString());
        var publicThread = (await Json(await pub.GetAsync($"{Public}/case"))).GetProperty("messages").EnumerateArray().ToList();
        Assert.Equal("Reporter reply", publicThread[^1].GetProperty("body").GetString());
        // The reporter's reply is anonymous in the audit trail too.
        Assert.Equal(0, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'case.reporter_message' AND object_id = (SELECT id::text FROM vio.\"case\" WHERE ref = '{reference}') AND actor_type <> 'anonymous'"));

        // Leaving ends the session.
        var leave = new HttpRequestMessage(HttpMethod.Delete, $"{Public}/session");
        leave.Headers.Add("X-SpeakUp-CSRF", csrf);
        Assert.True((await pub.SendAsync(leave)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await pub.GetAsync($"{Public}/case")).StatusCode);
    }

    [Fact]
    public async Task Status_flow_needs_a_finding_to_close_and_the_reporter_sees_closed()
    {
        var key = (await ReportAsync(Sara, true, "Case for the status test")).GetProperty("key").GetString()!;
        var reference = await RefOfAsync(key);
        var lead = C(Majed);
        Assert.True((await lead.SendAsync(Post($"{Api}/cases/{reference}/status", new { to = "triage" }))).IsSuccessStatusCode);
        Assert.True((await lead.SendAsync(Post($"{Api}/cases/{reference}/status", new { to = "investigating" }))).IsSuccessStatusCode);
        var e = await Problem(await lead.SendAsync(Post($"{Api}/cases/{reference}/status", new { to = "closed_sub" })), HttpStatusCode.BadRequest);
        Assert.Equal("finding_required", e.GetProperty("code").GetString());
        Assert.True((await lead.SendAsync(Post($"{Api}/cases/{reference}/status", new { to = "closed_sub", finding = "Confirmed by the access logs." }))).IsSuccessStatusCode);
        var d = await Json(await lead.GetAsync($"{Api}/cases/{reference}"));
        Assert.Equal("closed_sub", d.GetProperty("status").GetString());
        Assert.Equal(4, d.GetProperty("history").GetArrayLength());

        var (pub, _) = await SessionAsync(key);
        var c = await Json(await pub.GetAsync($"{Public}/case"));
        Assert.StartsWith("closed", c.GetProperty("status").GetString());
        Assert.DoesNotContain("Confirmed by the access logs.", c.GetRawText());
    }

    [Fact]
    public async Task Wrong_keys_get_one_generic_answer_and_are_rate_limited_per_client()
    {
        // A real Nour key does not open anything on another tenant: the same 404 as a made-up key.
        var key = (await ReportAsync(Sara, true, "Case for the cross-tenant test")).GetProperty("key").GetString()!;
        var other = f.Client(tenant: "test-b", user: null, lang: "en");
        var cross = await Problem(await other.PostAsJsonAsync($"{Public}/session", new { key }), HttpStatusCode.NotFound);
        var made = await Problem(await other.PostAsJsonAsync($"{Public}/session", new { key = "VC-AAAA-BBBB" }), HttpStatusCode.NotFound);
        Assert.Equal(made.GetProperty("code").GetString(), cross.GetProperty("code").GetString());

        for (var i = 0; i < 3; i++) await Problem(await other.PostAsJsonAsync($"{Public}/session", new { key = $"VC-ZZZZ-ZZ{i}{i}" }), HttpStatusCode.NotFound);
        var limited = await Problem(await other.PostAsJsonAsync($"{Public}/session", new { key }), HttpStatusCode.TooManyRequests);
        Assert.Equal("case_key_attempts", limited.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Public_pages_refuse_any_identity_and_stay_anonymous()
    {
        // Credentials on the anonymous channel are refused outright, never read: a dev identity, a bearer token or an API key.
        var c = f.Client(user: Sara, lang: "en");
        var refused = await Problem(await c.PostAsJsonAsync($"{Public}/reports", new { anonymous = false, categoryId = await CategoryAsync(), description = "Public path report" }), HttpStatusCode.BadRequest);
        Assert.Equal("identity_not_accepted", refused.GetProperty("code").GetString());
        var bearer = f.Client(user: null, lang: "en");
        bearer.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "abc");
        await Problem(await bearer.GetAsync($"{Public}/info"), HttpStatusCode.BadRequest);

        // Without credentials the report is anonymous whatever the body says, and other cookies are dropped before routing.
        var anon = f.Client(user: null, lang: "en");
        anon.DefaultRequestHeaders.Add("Cookie", "epms_session=someone");
        var body = await Json(await anon.PostAsJsonAsync($"{Public}/reports", new { anonymous = false, categoryId = await CategoryAsync(), description = "Public path report" }));
        Assert.True(body.GetProperty("anonymous").GetBoolean());
    }
}
