using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Modules.Aud.Application;
using Epms.Modules.Aud.Contracts;
using Epms.Modules.Aud.Domain;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M18 integration on the Nour seed: explorer filters, paging and drawer (hash recomputed), audit reads audited and hidden, Tenant Admin scope
/// (SDC-05), case events hidden, tamper detection (sticky red), WORM anchors, CSV/PDF exports (BOM, formula neutralised, 422 over 5k), elevated
/// access lifecycle with SoD and window enforcement, signed evidence packs (PAdES + manifest + hashes), failure without partial files, personal
/// evidence, auditor reads audited and cross-tenant isolation.
/// </summary>
[Collection("epms")]
public sealed class AudTests(EpmsFixture f)
{
    private const string Sara = "u01", Khalid = "u02", Reem = "u05", Omar = "u06", Lina = "u07", Abdullah = "u09";
    private const string A = "/api/v1/audit", E = "/api/v1/evidence";

    private HttpClient C(string user, string tenant = "nour") => f.Client(tenant: tenant, user: user);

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

    /// <summary>As superuser (RLS doesn't apply): every query names the tenant through {T}.</summary>
    private Task<long> Count(string sql) => f.ScalarAsync(sql.Replace("{T}", $"'{f.Nour.Id}'", StringComparison.Ordinal), f.Nour.Id, f.SuperConnectionString);
    private async Task<Guid> UserId(string handle) => (await C(handle).GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetGuid();

    private async Task BackfillAsync(Action<IAuditBackfill> record)
    {
        await using var scope = await f.TenantScope(f.Nour);
        var sp = scope.ServiceProvider;
        await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(_ => { record(sp.GetRequiredService<IAuditBackfill>()); return Task.CompletedTask; });
    }

    [Fact]
    public async Task Seed_has_history_a_green_chain_chained_anchors_and_grants()
    {
        Assert.True(await Count("SELECT count(*) FROM kernel.audit_event WHERE action = 'document.read_restricted' AND tenant_id = {T}") > 0);
        Assert.Equal(3, await Count("SELECT count(*) FROM kernel.audit_event WHERE actor_type = 'operator' AND tenant_id = {T}"));
        Assert.Equal(1, await Count("SELECT count(*) FROM aud.chain_status WHERE ok AND tenant_id = {T}"));
        Assert.Equal(31, await Count("SELECT count(*) FROM aud.anchor WHERE tenant_id = {T}"));
        // Every anchor after the first names the previous one's hash.
        Assert.Equal(0, await Count("""
            SELECT count(*) FROM aud.anchor a JOIN aud.anchor p ON p.date = a.date - 1 AND p.tenant_id = a.tenant_id WHERE a.tenant_id = {T} AND a.prev_anchor_hash IS DISTINCT FROM p.anchor_hash
            """));
        Assert.True(await Count("SELECT count(*) FROM aud.elevated_access WHERE status = 'expired' AND tenant_id = {T}") >= 1);
        Assert.True(await Count("SELECT count(*) FROM aud.elevated_access WHERE status = 'pending' AND tenant_id = {T}") >= 1);
        Assert.Equal(31, f.Worm.Keys.Count(k => k.StartsWith(f.Nour.Id.ToString(), StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Explorer_filters_pages_newest_first_and_the_drawer_proves_the_hash()
    {
        var omar = C(Omar);
        var page1 = await Json(await omar.GetAsync($"{A}/events?action=document.publish&limit=5"));
        var items = page1.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(5, items.Count);
        Assert.All(items, i => Assert.Equal("document.publish", i.GetProperty("action").GetString()));
        Assert.True(page1.GetProperty("approxTotal").GetInt64() > 5);
        var times = items.Select(i => i.GetProperty("at").GetDateTimeOffset()).ToList();
        Assert.Equal(times.OrderByDescending(t => t), times);
        var page2 = await Json(await omar.GetAsync($"{A}/events?action=document.publish&limit=5&cursor={page1.GetProperty("nextCursor").GetString()}"));
        var ids2 = page2.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()).ToList();
        Assert.Empty(ids2.Intersect(items.Select(i => i.GetProperty("id").GetString())));
        Assert.True(page2.GetProperty("items")[0].GetProperty("at").GetDateTimeOffset() <= times[^1]);

        // Actor and date range narrow it further.
        var actor = items[0].GetProperty("actor").GetProperty("id").GetString();
        var from = DateTimeOffset.UtcNow.AddDays(-10).ToString("O");
        var narrowed = await Json(await omar.GetAsync($"{A}/events?action=document.publish&actor={actor}&from={Uri.EscapeDataString(from)}"));
        Assert.All(narrowed.GetProperty("items").EnumerateArray(), i =>
        {
            Assert.Equal(actor, i.GetProperty("actor").GetProperty("id").GetString());
            Assert.True(i.GetProperty("at").GetDateTimeOffset() >= DateTimeOffset.Parse(from, System.Globalization.CultureInfo.InvariantCulture));
        });

        // Drawer: before → after, IP, device, prev/hash; the hash equals SHA-256(prev ‖ canonical row).
        var published = await Json(await omar.GetAsync($"{A}/events?action=document.publish&limit=1"));
        var id = published.GetProperty("items")[0].GetProperty("id").GetString();
        var d = await Json(await omar.GetAsync($"{A}/events/{id}"));
        Assert.True(d.GetProperty("hashValid").GetBoolean());
        Assert.Equal("approved", d.GetProperty("before").GetProperty("status").GetString());
        Assert.Equal("published", d.GetProperty("after").GetProperty("status").GetString());
        Assert.StartsWith("10.20.", d.GetProperty("ip").GetString());
        Assert.Equal("Chrome 131 · Windows", d.GetProperty("device").GetString());
        var seq = d.GetProperty("seq").GetInt64();
        await using (var conn = new NpgsqlConnection(f.SuperConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("""
                SELECT actor_id, actor_type, action, object_type, object_id, before::text, after::text, host(ip), user_agent, trace_id, at, prev_hash, hash
                FROM kernel.audit_event WHERE tenant_id = $1 AND seq = $2
                """, conn);
            cmd.Parameters.Add(new NpgsqlParameter { Value = f.Nour.Id });
            cmd.Parameters.Add(new NpgsqlParameter { Value = seq });
            await using var r = await cmd.ExecuteReaderAsync();
            Assert.True(await r.ReadAsync());
            string? S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
            string? N(string? json) => json is null ? null : AuditHasher.Canonicalize(System.Text.Json.Nodes.JsonNode.Parse(json));
            var row = new AuditRow(f.Nour.Id, seq, S(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), N(S(5)), N(S(6)), S(7), S(8), S(9),
                r.GetFieldValue<DateTimeOffset>(10));
            var prev = (byte[])r[11];
            Assert.Equal(Convert.ToHexStringLower((byte[])r[12]), Convert.ToHexStringLower(AuditHasher.Hash(prev, row)));
            Assert.Equal(Convert.ToHexStringLower(prev), d.GetProperty("prevHash").GetString());
        }

        // Opening the explorer and the drawer is audited, and those reads are hidden unless asked for.
        Assert.True(await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'audit.event_viewed' AND object_id = '{id}'") >= 1);
        var reads = await Json(await omar.GetAsync($"{A}/events?action=audit.event_viewed"));
        Assert.Empty(reads.GetProperty("items").EnumerateArray());
        var withReads = await Json(await omar.GetAsync($"{A}/events?action=audit.event_viewed&includeAuditReads=true"));
        Assert.NotEmpty(withReads.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Tenant_admin_sees_configuration_security_and_operator_events_only()
    {
        var admin = C(Abdullah);
        var page = await Json(await admin.GetAsync($"{A}/events?limit=200"));
        var families = page.GetProperty("items").EnumerateArray().Select(i => (i.GetProperty("family").GetString(), i.GetProperty("actorType").GetString())).ToList();
        Assert.NotEmpty(families);
        Assert.All(families, x => Assert.True(ActionFamily.ConfigFamilies.Contains(x.Item1) || x.Item2 == "operator", $"{x.Item1}/{x.Item2}"));
        // Server-side: asking for a document read returns nothing, and its drawer reads as missing.
        Assert.Empty((await Json(await admin.GetAsync($"{A}/events?action=document.read_restricted"))).GetProperty("items").EnumerateArray());
        var docEvent = (await Json(await C(Omar).GetAsync($"{A}/events?action=document.read_restricted&limit=1"))).GetProperty("items")[0].GetProperty("id").GetString();
        await Problem(await admin.GetAsync($"{A}/events/{docEvent}"), HttpStatusCode.NotFound);
        // TEN-09: the operator session is there and filterable.
        var ops = await Json(await admin.GetAsync($"{A}/events?operatorOnly=true"));
        Assert.Equal(3, ops.GetProperty("items").GetArrayLength());
        Assert.All(ops.GetProperty("items").EnumerateArray(), i => Assert.Equal("operator", i.GetProperty("actorType").GetString()));
        // Status without anchors; no anchors list; no export.
        var status = await Json(await admin.GetAsync($"{A}/status"));
        Assert.True(status.GetProperty("configEventsOnly").GetBoolean());
        Assert.Equal(JsonValueKind.Null, status.GetProperty("lastAnchor").ValueKind);
        await Problem(await admin.GetAsync($"{A}/anchors"), HttpStatusCode.Forbidden);
        await Problem(await admin.PostAsJsonAsync($"{A}/exports", new { format = "csv" }), HttpStatusCode.Forbidden);
        // Everyone else has no explorer.
        await Problem(await C(Sara).GetAsync($"{A}/events"), HttpStatusCode.Forbidden);
        await Problem(await C(Reem).GetAsync($"{A}/events"), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Case_events_stay_out_of_the_explorer_without_the_cases_grant()
    {
        await BackfillAsync(b => b.RecordAt(DateTimeOffset.UtcNow.AddMinutes(-1), null, "system", "case.note_added", "violation_case", Guid.NewGuid().ToString(), null,
            new { note = "x" }, null, null));
        var omar = C(Omar);
        Assert.Empty((await Json(await omar.GetAsync($"{A}/events?action=case.note_added"))).GetProperty("items").EnumerateArray());
        Assert.Empty((await Json(await omar.GetAsync($"{A}/events?objectType=violation_case"))).GetProperty("items").EnumerateArray());
        Assert.DoesNotContain("case.note_added", (await Json(await omar.GetAsync($"{A}/actions"))).GetProperty("items").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task A_tampered_row_turns_the_chain_red_and_stays_red()
    {
        await Json(await C(Omar).PostAsync($"{A}/verify", null));
        var seq = await Count("SELECT max(seq) - 3 FROM kernel.audit_event WHERE tenant_id = {T}");
        var original = (await Scalar($"SELECT object_id FROM kernel.audit_event WHERE seq = {seq}"))!;
        try
        {
            await SuperExec($"UPDATE kernel.audit_event SET object_id = 'tampered' WHERE seq = {seq}");
            var accepted = await C(Omar).PostAsync($"{A}/verify", null);
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            var status = await Json(await C(Lina).GetAsync($"{A}/status"));
            Assert.False(status.GetProperty("ok").GetBoolean());
            Assert.Equal(seq, status.GetProperty("firstBrokenSeq").GetInt64());
            Assert.True(await Count("SELECT count(*) FROM kernel.audit_event WHERE action = 'audit.chain_broken'") >= 1);
            Assert.True(await Count("SELECT count(*) FROM kernel.outbox_message WHERE type = 'Aud.ChainBroken'") >= 1);
            Assert.True(await Count("SELECT count(*) FROM kernel.outbox_message WHERE type = 'Ntf.NotificationRaised' AND payload->>'eventKey' = 'audit.chain_broken'") >= 1);
            // Restoring the row does not clear the status: only an operator incident does.
            await SuperExec($"UPDATE kernel.audit_event SET object_id = '{original}' WHERE seq = {seq}");
            await Json(await C(Omar).PostAsync($"{A}/verify", null));
            Assert.False((await Json(await C(Omar).GetAsync($"{A}/status"))).GetProperty("ok").GetBoolean());
        }
        finally
        {
            await SuperExec($"UPDATE kernel.audit_event SET object_id = '{original}' WHERE seq = {seq}");
            await SuperExec("UPDATE aud.chain_status SET ok = true, first_broken_seq = NULL, broken_at = NULL", replica: false);
        }
        Assert.True((await Json(await C(Omar).PostAsync($"{A}/verify", null))).GetProperty("ok").GetBoolean());
    }

    private async Task<string?> Scalar(string sql)
    {
        await using var conn = new NpgsqlConnection(f.SuperConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql.Replace("FROM kernel.audit_event WHERE", $"FROM kernel.audit_event WHERE tenant_id = '{f.Nour.Id}' AND", StringComparison.Ordinal), conn);
        return (await cmd.ExecuteScalarAsync())?.ToString();
    }

    /// <summary>As the database superuser with triggers off (the "superuser alters one audit row" scenario): the immutability trigger can't stop that.</summary>
    private async Task SuperExec(string sql, bool replica = true)
    {
        await using var conn = new NpgsqlConnection(f.SuperConnectionString);
        await conn.OpenAsync();
        var scoped = sql.Contains("WHERE", StringComparison.Ordinal) ? sql.Replace("WHERE", $"WHERE tenant_id = '{f.Nour.Id}' AND", StringComparison.Ordinal) : $"{sql} WHERE tenant_id = '{f.Nour.Id}'";
        await using var cmd = new NpgsqlCommand((replica ? "SET session_replication_role = replica; " : "") + scoped + "; SET session_replication_role = origin;", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Anchors_chain_and_cannot_be_overwritten_or_deleted()
    {
        await using var scope = await f.TenantScope(f.Nour);
        var anchors = scope.ServiceProvider.GetRequiredService<AnchorService>();
        var date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(5);
        var row = await anchors.AnchorAsync(date, default);
        var prev = await Count($"SELECT count(*) FROM aud.anchor WHERE tenant_id = {{T}} AND date < '{date:yyyy-MM-dd}' AND anchor_hash = '\\x{Convert.ToHexStringLower(row.PrevAnchorHash!)}'::bytea");
        Assert.Equal(1, prev);
        Assert.True(f.Worm.LockedUntil(row.ObjectKey) >= DateTimeOffset.UtcNow.AddYears(7).AddDays(-1));
        await Assert.ThrowsAsync<WormViolationException>(() => f.Worm.DeleteAsync(row.ObjectKey, default));
        await Assert.ThrowsAsync<WormViolationException>(() => f.Worm.PutAsync(row.ObjectKey, [1], DateTimeOffset.UtcNow.AddDays(1), default));
        // The stored object is the signed canonical body; its hash is the anchor hash.
        using var doc = JsonDocument.Parse((await f.Worm.GetAsync(row.ObjectKey, default))!);
        var o = doc.RootElement;
        var body = AnchorDocument.Body(f.Nour.Id, date, o.GetProperty("seq").GetInt64(), Convert.FromHexString(o.GetProperty("hash").GetString()!),
            Convert.FromHexString(o.GetProperty("prevAnchorHash").GetString()!));
        Assert.Equal(row.AnchorHash, AnchorDocument.Hash(body));
        Assert.NotNull(Cms.VerifyDetached(Encoding.UTF8.GetBytes(body), Convert.FromBase64String(o.GetProperty("signature").GetString()!)));
        // Running it again for the same date is a no-op; the API lists and serves it (audit.verify only).
        Assert.Equal(row.AnchorHash, (await anchors.AnchorAsync(date, default)).AnchorHash);
        var list = await Json(await C(Lina).GetAsync($"{A}/anchors"));
        Assert.Contains(list.GetProperty("items").EnumerateArray(), a => a.GetProperty("date").GetString() == date.ToString("yyyy-MM-dd"));
        Assert.Equal(HttpStatusCode.OK, (await C(Lina).GetAsync($"{A}/anchors/{date:yyyy-MM-dd}")).StatusCode);
    }

    [Fact]
    public async Task Exports_are_async_audited_csv_with_bom_and_neutralised_formulas_pdf_capped()
    {
        await BackfillAsync(b => b.RecordAt(DateTimeOffset.UtcNow.AddMinutes(-2), null, "system", "config.update", "config", "=HYPERLINK(\"http://evil\")", null,
            new { code = "=1+2" }, "10.9.9.9", null));
        var omar = C(Omar);
        var job = await Json(await omar.PostAsJsonAsync($"{A}/exports", new { format = "csv", filters = new { ip = "10.9.9.9" } }));
        Assert.Equal("queued", job.GetProperty("status").GetString());
        await f.DrainJobsAsync();
        var done = await Json(await omar.GetAsync($"{A}/exports/{job.GetProperty("id").GetString()}"));
        Assert.Equal("done", done.GetProperty("status").GetString());
        var url = done.GetProperty("files")[0].GetProperty("url").GetString()!;
        var bytes = await omar.GetByteArrayAsync(url);
        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]);
        var csv = Encoding.UTF8.GetString(bytes[3..]);
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Time,Time (UTC),Actor,Action,Object type,Object ID,Object,IP,User agent,Seq,Hash", lines[0]);
        Assert.Contains("'=HYPERLINK", csv);
        Assert.Contains("'=1+2", csv);
        Assert.DoesNotContain(",=", csv);
        Assert.True(await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'export.audit_csv' AND object_id = '{job.GetProperty("id").GetString()}'") == 1);
        // Another person can't read someone else's export.
        await Problem(await C(Lina).GetAsync($"{A}/exports/{job.GetProperty("id").GetString()}"), HttpStatusCode.NotFound);

        // PDF: more than 5,000 rows → 422 with the CSV suggestion; a small one renders.
        var at = DateTimeOffset.UtcNow.AddHours(-3);
        await BackfillAsync(b => { for (var i = 0; i < 5_001; i++) b.RecordAt(at, null, "system", "config.bulk_test", "config", $"k{i}", null, null, null, null); });
        await Problem(await omar.PostAsJsonAsync($"{A}/exports", new { format = "pdf", filters = new { action = "config.bulk_test" } }), (HttpStatusCode)422);
        var pdf = await Json(await omar.PostAsJsonAsync($"{A}/exports", new { format = "pdf", filters = new { action = "document.retire" } }));
        await f.DrainJobsAsync();
        var pdfDone = await Json(await omar.GetAsync($"{A}/exports/{pdf.GetProperty("id").GetString()}"));
        Assert.Equal("done", pdfDone.GetProperty("status").GetString());
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString((await omar.GetByteArrayAsync(pdfDone.GetProperty("files")[0].GetProperty("url").GetString()!))[..4]));
    }

    [Fact]
    public async Task Elevated_access_lifecycle_sod_window_and_scope()
    {
        // John (u10) is an external auditor account: no assignment on the Restricted Finance document.
        const string John = "u10";
        var lina = await UserId(John);
        var omar = C(Omar);
        var admin = C(Abdullah);
        // Before: the auditor can't open the Restricted Finance document.
        await Problem(await C(John).GetAsync("/api/v1/lib/documents/POL-FN-0009"), HttpStatusCode.NotFound);
        // Over the maximum → 400; no reason → 400; a non-holder can't request.
        await Problem(await omar.PostAsJsonAsync($"{A}/elevated-access", new { granteeId = lina, classification = "restricted", orgUnits = new[] { "FIN" }, days = 45, reason = "x" }),
            HttpStatusCode.BadRequest);
        await Problem(await omar.PostAsJsonAsync($"{A}/elevated-access", new { granteeId = lina, orgUnits = new[] { "FIN" }, days = 14, reason = "" }), HttpStatusCode.BadRequest);
        await Problem(await C(Sara).PostAsJsonAsync($"{A}/elevated-access", new { orgUnits = new[] { "FIN" }, days = 2, reason = "x" }), HttpStatusCode.Forbidden);

        // Out-of-scope grant (HR) leaves the Finance document closed.
        var hr = await Json(await omar.PostAsJsonAsync($"{A}/elevated-access", new { granteeId = lina, classification = "restricted", orgUnits = new[] { "HR" }, days = 2, reason = "HR sample" }));
        await Json(await admin.PostAsync($"{A}/elevated-access/{hr.GetProperty("id").GetString()}/approve", null));
        await Problem(await C(John).GetAsync("/api/v1/lib/documents/POL-FN-0009"), HttpStatusCode.NotFound);
        await Json(await admin.PostAsync($"{A}/elevated-access/{hr.GetProperty("id").GetString()}/revoke", null));

        // Compliance requests 14 days of Restricted Finance for the auditor; the requester can't approve it (SoD), the Tenant Admin can.
        var req = await Json(await omar.PostAsJsonAsync($"{A}/elevated-access", new { granteeId = lina, classification = "restricted", orgUnits = new[] { "FIN" }, days = 14, reason = "Year-end audit" }));
        var id = req.GetProperty("id").GetString();
        Assert.Equal("pending", req.GetProperty("status").GetString());
        var sod = await Problem(await omar.PostAsync($"{A}/elevated-access/{id}/approve", null), HttpStatusCode.Forbidden);
        Assert.Equal("sod_violation", sod.GetProperty("code").GetString());
        var approved = await Json(await admin.PostAsync($"{A}/elevated-access/{id}/approve", null));
        Assert.Equal("active", approved.GetProperty("status").GetString());
        await Json(await C(John).GetAsync("/api/v1/lib/documents/POL-FN-0009"));
        var banner = await Json(await C(John).GetAsync($"{A}/elevated-access/active"));
        Assert.True(banner.GetProperty("active").GetBoolean());

        // At the end time the access is gone at once (window checked on read), and the 5-minute job marks it expired.
        try
        {
            f.Clock.Offset = TimeSpan.FromDays(14).Add(TimeSpan.FromMinutes(1));
            await Problem(await C(John).GetAsync("/api/v1/lib/documents/POL-FN-0009"), HttpStatusCode.NotFound);
            await using (var scope = await f.TenantScope(f.Nour))
                Assert.True(await scope.ServiceProvider.GetRequiredService<ElevatedService>().ExpireAsync(default) >= 1);
            Assert.Equal(1, await Count($"SELECT count(*) FROM aud.elevated_access WHERE id = '{id}' AND status = 'expired'"));
            Assert.True(await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'elevated.expired' AND object_id = '{id}'") == 1);
        }
        finally { f.Clock.Offset = TimeSpan.Zero; }
        Assert.True(await Count($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Aud.ElevatedAccessGranted' AND payload->>'grantId' = '{id}'") == 1);
    }

    private async Task<string> FrameworkIdAsync() =>
        (await Json(await C(Omar).GetAsync("/api/v1/frameworks"))).GetProperty("items").EnumerateArray()
        .First(x => !x.TryGetProperty("active", out var a) || a.GetBoolean()).GetProperty("id").GetString()!;

    [Fact]
    public async Task Evidence_pack_is_signed_complete_audited_and_private_to_its_requester()
    {
        var omar = C(Omar);
        var fw = await FrameworkIdAsync();
        var from = new DateOnly(DateTime.UtcNow.Year - 2, 1, 1);
        var to = DateOnly.FromDateTime(DateTime.UtcNow);
        var queued = await Json(await omar.PostAsJsonAsync($"{E}/packs", new
        {
            scopeType = "framework", scopeRefs = new[] { fw }, from, to,
            contents = new[] { "versions", "approvals", "attestations", "exceptions", "mappings", "audit_extract" }, language = "en",
        }));
        var id = queued.GetProperty("id").GetString()!;
        Assert.Equal("queued", queued.GetProperty("status").GetString());
        await f.DrainJobsAsync();
        var pack = await Json(await omar.GetAsync($"{E}/packs/{id}"));
        Assert.True(pack.GetProperty("status").GetString() == "done", pack.ToString());
        Assert.Equal(100, pack.GetProperty("progress").GetInt32());

        // The PDF carries a valid PAdES-B-B signature (ETSI.CAdES.detached, ESS signing-certificate-v2, whole file covered).
        var pdf = await omar.GetByteArrayAsync(pack.GetProperty("pdfUrl").GetString()!);
        var sig = PdfSigner.Verify(pdf);
        Assert.NotNull(sig);
        Assert.True(sig!.Valid);
        Assert.Equal("ETSI.CAdES.detached", sig.SubFilter);
        Assert.True(sig.HasEssSigningCertificateV2);
        Assert.True(sig.CoversWholeFile);
        Assert.StartsWith("EPMS Evidence Service", sig.Signer);
        using (var parsed = UglyToad.PdfPig.PdfDocument.Open(pdf)) Assert.True(parsed.NumberOfPages >= 3);

        // The ZIP: manifest + detached signature, CSVs, documents, and every hash matches.
        var zip = await omar.GetByteArrayAsync(pack.GetProperty("zipUrl").GetString()!);
        using var archive = new ZipArchive(new MemoryStream(zip));
        byte[] Read(string name) { using var s = archive.GetEntry(name)!.Open(); using var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray(); }
        var manifestBytes = Read("manifest.json");
        Assert.NotNull(Cms.VerifyDetached(manifestBytes, Read("manifest.sig")));
        using var manifest = JsonDocument.Parse(manifestBytes);
        var files = manifest.RootElement.GetProperty("files").EnumerateArray().ToList();
        Assert.Contains(files, x => x.GetProperty("path").GetString() == "report.pdf");
        Assert.Contains(files, x => x.GetProperty("path").GetString() == "csv/attestations.csv");
        Assert.Contains(files, x => x.GetProperty("path").GetString() == "csv/mappings.csv");
        foreach (var file in files)
            Assert.Equal(file.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(Read(file.GetProperty("path").GetString()!))));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(manifestBytes)), pack.GetProperty("manifestSha256").GetString());
        Assert.True(manifest.RootElement.GetProperty("auditChain").GetProperty("headSeq").GetInt64() > 0);
        Assert.Equal(Encoding.UTF8.GetPreamble(), Read("csv/attestations.csv")[..3]);

        // Offline verification (epms-verify) agrees, and names a changed file.
        var tmp = Path.Combine(Path.GetTempPath(), $"pack-{id}.zip");
        await File.WriteAllBytesAsync(tmp, zip);
        var ok = EpmsVerify.Verifier.VerifyPack(tmp, null, null);
        Assert.True(ok.Ok, string.Join("; ", ok.Messages));

        // Audited with the scope, period, contents and manifest hash; the requester is notified.
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'export.evidence_pack' AND object_id = '{id}' AND after->>'manifestSha256' = '{pack.GetProperty("manifestSha256").GetString()}'"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Ntf.NotificationRaised' AND payload->>'eventKey' = 'evidence.pack_ready' AND payload->>'objectId' = '{id}'"));

        // Others with evidence.export see the row but never the files; without the permission it's 403.
        var other = await Json(await C(Lina).GetAsync($"{E}/packs/{id}"));
        Assert.Equal(JsonValueKind.Null, other.GetProperty("pdfUrl").ValueKind);
        Assert.False(other.GetProperty("mine").GetBoolean());
        await Problem(await C(Khalid).PostAsJsonAsync($"{E}/packs", new { scopeType = "framework", scopeRefs = new[] { fw }, contents = new[] { "mappings" } }), HttpStatusCode.Forbidden);
        await Problem(await C(Sara).PostAsJsonAsync($"{E}/packs", new { scopeType = "framework", scopeRefs = new[] { fw }, contents = new[] { "mappings" } }), HttpStatusCode.Forbidden);
        // Policy Admin can build packs but not an audit-log extract (no audit.view).
        await Problem(await C(Reem).PostAsJsonAsync($"{E}/packs", new { scopeType = "framework", scopeRefs = new[] { fw }, contents = new[] { "audit_extract" } }), HttpStatusCode.Forbidden);
        // The Auditor template can generate.
        Assert.Equal(HttpStatusCode.Accepted, (await C(Lina).PostAsJsonAsync($"{E}/packs", new { scopeType = "documents", scopeRefs = new[] { "POL-IT-0012" }, contents = new[] { "versions" } })).StatusCode);
    }

    private sealed class StubProvider(string key, Func<CancellationToken, Task> behaviour) : IEvidenceSectionProvider
    {
        public string Key => key;
        public async Task<EvidenceSection> BuildAsync(EvidenceScope scope, EvidencePeriod period, string language, CancellationToken ct)
        {
            await behaviour(ct);
            return new EvidenceSection(key, key, [], [], [], []);
        }
    }

    [Fact]
    public async Task A_failing_or_slow_section_fails_the_pack_and_no_file_is_kept()
    {
        var omar = await UserId(Omar);
        foreach (var (stub, reason) in new (IEvidenceSectionProvider, string)[]
                 {
                     (new StubProvider("versions", _ => throw new InvalidOperationException("boom")), "section_failed:versions"),
                     (new StubProvider("versions", ct => Task.Delay(TimeSpan.FromSeconds(30), ct)), "section_timeout:versions"),
                 })
        {
            var pack = new EvidencePack
            {
                Id = Guid.CreateVersion7(), TenantId = f.Nour.Id, Name = "stub", ScopeType = "documents", ScopeRefs = ["POL-IT-0012"], PeriodFrom = new DateOnly(2026, 1, 1),
                PeriodTo = new DateOnly(2026, 12, 31), Contents = ["versions"], Language = "en", RequestedBy = omar, CreatedAt = DateTimeOffset.UtcNow,
                ExpiresAt = DateTimeOffset.UtcNow.AddDays(90),
            };
            var files = await Count("SELECT count(*) FROM kernel.file_object WHERE owner_module = 'aud' AND tenant_id = {T}");
            var ex = await Assert.ThrowsAsync<PackFailedException>(() => new AudRunAs(f.Services.GetRequiredService<Epms.Kernel.Events.ITenantScopeFactory>(), new FixedTenant(f.Nour))
                .ExecuteAsync(omar, "test", sp => ActivatorUtilities.CreateInstance<PackBuilder>(sp, (IEnumerable<IEvidenceSectionProvider>)[stub])
                    .BuildAsync(pack, TimeSpan.FromMilliseconds(300), _ => Task.CompletedTask, default), default));
            Assert.Equal(reason, ex.Reason);
            Assert.Equal(files, await Count("SELECT count(*) FROM kernel.file_object WHERE owner_module = 'aud' AND tenant_id = {T}"));
        }
    }

    private sealed class FixedTenant(Epms.Kernel.Tenancy.TenantInfo t) : Epms.Kernel.Tenancy.ITenantContext
    {
        public bool HasTenant => true;
        public Guid TenantId => t.Id;
        public Epms.Kernel.Tenancy.TenantInfo? Tenant => t;
        public void Set(Epms.Kernel.Tenancy.TenantInfo tenant) { }
    }

    [Fact]
    public async Task Personal_evidence_contains_only_my_records()
    {
        var sara = C(Sara);
        var r = await Json(await sara.PostAsJsonAsync($"{E}/personal", new { format = "both" }));
        Assert.Equal("done", r.GetProperty("status").GetString());
        var files = r.GetProperty("files").EnumerateArray().ToList();
        Assert.Equal(2, files.Count);
        var csv = Encoding.UTF8.GetString(await sara.GetByteArrayAsync(files.First(x => x.GetProperty("name").GetString()!.EndsWith(".csv", StringComparison.Ordinal)).GetProperty("url").GetString()!));
        var mine = await Count($"SELECT count(*) FROM att.attestation WHERE user_id = '{await UserId(Sara)}' AND status <> 'cancelled'");
        Assert.Equal(mine, r.GetProperty("rowCount").GetInt64());
        Assert.Equal(mine + 1, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'export.personal_evidence' AND object_id = '{r.GetProperty("id").GetString()}'"));
        // There is no way to ask for someone else: a user parameter is ignored.
        var again = await Json(await sara.PostAsJsonAsync($"{E}/personal?userId={await UserId(Omar)}", new { format = "csv", userId = await UserId(Omar) }));
        Assert.Equal(mine, again.GetProperty("rowCount").GetInt64());
    }

    [Fact]
    public async Task Auditor_reads_are_audited_and_mutations_refused()
    {
        var lina = C(Lina);
        var me = (await UserId(Lina)).ToString();
        var before = await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'auditor.read' AND actor_id = '{me}'");
        string[] reads = ["/api/v1/lib/documents/POL-IT-0012", "/api/v1/reports/dashboard/summary", $"{A}/status", $"{E}/packs", "/api/v1/frameworks",
            "/api/v1/exceptions", "/api/v1/reports/saved", $"{A}/actions", "/api/v1/lib/documents", $"{A}/anchors"];
        foreach (var path in reads) Assert.True((await lina.GetAsync(path)).IsSuccessStatusCode, path);
        Assert.Equal(before + reads.Length, await Count($"SELECT count(*) FROM kernel.audit_event WHERE action = 'auditor.read' AND actor_id = '{me}' AND after->>'actor_role' = 'auditor'"));
        // Read-only: mutations are refused.
        Assert.Equal(HttpStatusCode.Forbidden, (await lina.PostAsJsonAsync("/api/v1/reports/saved", new { name = "x", source = "documents", groupBy = "status", fields = new[] { "documents" } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lina.PostAsJsonAsync($"{A}/elevated-access/{Guid.NewGuid()}/approve", new { })).StatusCode);
    }

    [Fact]
    public async Task Legacy_audit_import_is_break_glass_labelled_appended_and_never_resolves_people()
    {
        var future = DateTimeOffset.UtcNow.AddDays(2).ToString("O");
        var csv = "at,actor,action,object_type,object_id,label,ip\n" +
                  "2024-03-01T09:00:00Z,omar.alzahrani@nour.example,document.published,document,POL-LEGACY-1,Legacy policy v1,10.1.1.1\n" +
                  $"{future},someone@old.example,document.published,document,POL-LEGACY-2,Future,\n";
        // Compliance (audit.verify) can't run it; only the dedicated audit.import grant (no template has it) can.
        var compliance = C(Omar);
        var fileId = await FilePipelineTests.UploadAsync(f, compliance, "legacy.csv", Encoding.UTF8.GetBytes(csv), "text/csv");
        Assert.Equal(HttpStatusCode.Forbidden, (await compliance.PostAsJsonAsync("/api/v1/kernel/imports", new { importerKey = "aud.legacy_events", fileId })).StatusCode);

        var breakGlass = f.Client(user: Abdullah);
        breakGlass.DefaultRequestHeaders.Add("X-Dev-Permissions", "audit.import");
        var importer = (await UserId(Abdullah)).ToString();
        fileId = await FilePipelineTests.UploadAsync(f, breakGlass, "legacy.csv", Encoding.UTF8.GetBytes(csv), "text/csv");
        var job = await Json(await breakGlass.PostAsJsonAsync("/api/v1/kernel/imports", new { importerKey = "aud.legacy_events", fileId }));
        var id = job.GetProperty("id").GetString();
        var dry = await Json(await breakGlass.PostAsync($"/api/v1/kernel/imports/{id}/dry-run", null));
        Assert.Equal(1, dry.GetProperty("counts").GetProperty("create").GetInt32());
        Assert.Equal(1, dry.GetProperty("counts").GetProperty("error").GetInt32()); // the future time
        var head = await Count("SELECT max(seq) FROM kernel.audit_event WHERE tenant_id = {T}");
        Assert.Equal(HttpStatusCode.Accepted, (await breakGlass.PostAsync($"/api/v1/kernel/imports/{id}/commit", null)).StatusCode);
        await f.DrainJobsAsync();

        // Appended after the existing head (never spliced in), marked legacy, no EPMS actor, importer recorded; the chain still verifies.
        Assert.True(await Count("SELECT min(seq) FROM kernel.audit_event WHERE tenant_id = {T} AND action = 'legacy.document.published'") > head);
        Assert.Equal(1, await Count($$"""
            SELECT count(*) FROM kernel.audit_event WHERE tenant_id = {T} AND action = 'legacy.document.published' AND object_type = 'legacy.document'
              AND object_id = 'POL-LEGACY-1' AND actor_id IS NULL AND actor_type = 'system' AND after->>'legacy' = 'true'
              AND after->>'legacy_actor' = 'omar.alzahrani@nour.example' AND after->>'imported_by' = '{{importer}}'
            """));
        Assert.Equal(0, await Count("SELECT count(*) FROM kernel.audit_event WHERE tenant_id = {T} AND object_id = 'POL-LEGACY-2'"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.audit_event WHERE tenant_id = {{T}} AND action = 'audit.legacy_imported' AND after->>'imported_by' = '{importer}'"));
        var legacy = await Json(await C(Omar).GetAsync($"{A}/events?objectId=POL-LEGACY-1"));
        Assert.Equal("legacy", legacy.GetProperty("items")[0].GetProperty("family").GetString());
        Assert.True((await Json(await C(Omar).PostAsync($"{A}/verify", null))).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Auditor_reads_are_logged_whatever_the_path_casing_and_on_later_explorer_pages()
    {
        var lina = C(Lina);
        var me = (await UserId(Lina)).ToString();
        async Task<long> Reads() => await Count($"SELECT count(*) FROM kernel.audit_event WHERE tenant_id = {{T}} AND action = 'auditor.read' AND actor_id = '{me}'");
        var before = await Reads();
        Assert.True((await lina.GetAsync("/API/V1/AUDIT/STATUS")).IsSuccessStatusCode);
        Assert.True((await lina.GetAsync("/Api/V1/Lib/Documents/POL-IT-0012")).IsSuccessStatusCode);
        Assert.Equal(before + 2, await Reads());
        // The explorer's first page and the drawer write their own events; page 2+ (cursor) is logged by the middleware.
        var page1 = await Json(await lina.GetAsync($"{A}/events?limit=5"));
        Assert.Equal(before + 2, await Reads());
        Assert.True((await lina.GetAsync($"{A}/events?limit=5&cursor={page1.GetProperty("nextCursor").GetString()}")).IsSuccessStatusCode);
        Assert.Equal(before + 3, await Reads());
        // The banner poll isn't a content read.
        await lina.GetAsync($"{A}/elevated-access/active");
        Assert.Equal(before + 3, await Reads());
    }

    [Fact]
    public async Task Legacy_case_events_stay_hidden_and_need_audit_cases_to_import()
    {
        var marker = $"LEGACY-CASE-{Guid.NewGuid():N}";
        await BackfillAsync(b =>
        {
            b.RecordAt(DateTimeOffset.UtcNow.AddDays(-400), null, "system", "legacy.case.note_added", "legacy.violation_case", marker, null, new { legacy = true }, null, null);
            b.RecordAt(DateTimeOffset.UtcNow.AddDays(-400), null, "system", "legacy.document.published", "legacy.violation_case", marker, null, new { legacy = true }, null, null);
        });
        foreach (var who in new[] { Lina, Omar })
        {
            Assert.Empty((await Json(await C(who).GetAsync($"{A}/events?objectId={marker}&includeAuditReads=true"))).GetProperty("items").EnumerateArray());
            Assert.Empty((await Json(await C(who).GetAsync($"{A}/events?objectType=legacy.violation_case"))).GetProperty("items").EnumerateArray());
            Assert.DoesNotContain("legacy.case.note_added", (await Json(await C(who).GetAsync($"{A}/actions"))).GetProperty("items").EnumerateArray().Select(x => x.GetString()));
        }
        // With the cases grant they show.
        var cases = f.Client(user: Omar);
        cases.DefaultRequestHeaders.Add("X-Dev-Permissions", "audit.cases");
        Assert.Equal(2, (await Json(await cases.GetAsync($"{A}/events?objectId={marker}"))).GetProperty("items").GetArrayLength());

        // The importer refuses case rows to someone without audit.cases.
        var breakGlass = f.Client(user: Abdullah);
        breakGlass.DefaultRequestHeaders.Add("X-Dev-Permissions", "audit.import");
        var csv = "at,actor,action,object_type,object_id,label,ip\n2024-02-01T09:00:00Z,x@old.example,case.note_added,violation_case,C-1,,\n";
        var fileId = await FilePipelineTests.UploadAsync(f, breakGlass, "legacy-cases.csv", Encoding.UTF8.GetBytes(csv), "text/csv");
        var job = await Json(await breakGlass.PostAsJsonAsync("/api/v1/kernel/imports", new { importerKey = "aud.legacy_events", fileId }));
        var dry = await Json(await breakGlass.PostAsync($"/api/v1/kernel/imports/{job.GetProperty("id").GetString()}/dry-run", null));
        Assert.Equal(0, dry.GetProperty("counts").GetProperty("create").GetInt32());
        Assert.Equal(1, dry.GetProperty("counts").GetProperty("error").GetInt32());
    }

    [Fact]
    public async Task Empty_whitespace_and_invalid_cursors_are_logged_exactly_once()
    {
        var lina = C(Lina);
        var me = (await UserId(Lina)).ToString();
        async Task<long> Events() => await Count($"SELECT count(*) FROM kernel.audit_event WHERE tenant_id = {{T}} AND actor_id = '{me}' AND action IN ('audit.viewed', 'auditor.read')");
        var page1 = await Json(await lina.GetAsync($"{A}/events?limit=3"));
        foreach (var cursor in new[] { "", "%20%20", "not-a-cursor", Uri.EscapeDataString(page1.GetProperty("nextCursor").GetString()!) })
        {
            var before = await Events();
            Assert.True((await lina.GetAsync($"{A}/events?limit=3&cursor={cursor}")).IsSuccessStatusCode, cursor);
            Assert.Equal(before + 1, await Events());
        }
    }

    [Fact]
    public async Task Another_tenant_never_sees_these_events_packs_or_grants()
    {
        var marker = $"cross-tenant-{Guid.NewGuid():N}";
        await BackfillAsync(b => b.RecordAt(DateTimeOffset.UtcNow.AddMinutes(-1), null, "system", "config.update", "config", marker, null, null, null, null));
        var other = f.Client(tenant: "test-b", user: "u06");
        var page = await Json(await other.GetAsync($"{A}/events?objectId={marker}"));
        Assert.Empty(page.GetProperty("items").EnumerateArray());
        var nourEvent = (await Json(await C(Omar).GetAsync($"{A}/events?objectId={marker}"))).GetProperty("items")[0].GetProperty("id").GetString();
        await Problem(await other.GetAsync($"{A}/events/{nourEvent}"), HttpStatusCode.NotFound);
        Assert.DoesNotContain((await Json(await other.GetAsync($"{A}/elevated-access"))).GetProperty("items").EnumerateArray(),
            g => g.GetProperty("reason").GetString() == "Year-end audit");
    }
}
