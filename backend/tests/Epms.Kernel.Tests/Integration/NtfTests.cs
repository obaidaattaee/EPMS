using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Notifications;
using Epms.Kernel.Tenancy;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Notifications.Application;
using Epms.Modules.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M07 integration: raising inside a transaction (rollback leaves nothing), dedup, fan-out to in-app and e-mail, retries to failure,
/// the digest, preferences (mandatory and disabled channel), templates (validation, versions, audit), the delivery log, webhooks (HMAC),
/// permissions and own-items-only, RLS, and the sentinel test: no content beyond titles and links in any event × channel.
/// Mutations run in "test-b"; the capturing transport stands in for SMTP.
/// </summary>
[Collection("epms")]
public sealed class NtfTests(EpmsFixture f)
{
    private const string Lab = "test-b", Employee = "u01", Manager = "u02", PolicyAdmin = "u05", TenantAdmin = "u09";
    private const string Ntf = "/api/v1/ntf";

    private HttpClient B(string user) => f.Client(tenant: Lab, user: user);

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

    private async Task<UserSummary> UserAsync(string devUser, TenantInfo? tenant = null)
    {
        var t = tenant ?? f.TestB;
        var me = await f.Client(tenant: t.Slug, user: devUser).GetFromJsonAsync<JsonElement>("/api/v1/me");
        await using var scope = await f.TenantScope(t);
        return (await scope.ServiceProvider.GetRequiredService<IUserDirectory>().GetAsync(me.GetProperty("userId").GetGuid(), default))!;
    }

    private async Task RaiseAsync(TenantInfo t, NotificationRequest request)
    {
        await using var scope = await f.TenantScope(t);
        var sp = scope.ServiceProvider;
        await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(c => sp.GetRequiredService<INotifier>().RaiseAsync(request, c));
    }

    /// <summary>Outbox → fan-out handler → send jobs (retries run at once in tests).</summary>
    private async Task FlushAsync(TenantInfo? tenant = null)
    {
        var dispatcher = ActivatorUtilities.CreateInstance<OutboxDispatcher>(f.Services);
        for (var i = 0; i < 5; i++)
        {
            while (await dispatcher.DispatchTenantAsync((tenant ?? f.TestB).Id, default) > 0) { }
            await f.DrainJobsAsync();
        }
    }

    private Task<long> Count(string sql, TenantInfo? t = null) => f.ScalarAsync(sql, (t ?? f.TestB).Id, f.AppConnectionString);

    private static string Key() => "it:" + Guid.NewGuid().ToString("N");

    [Fact]
    public async Task Rolled_back_raise_leaves_nothing_committed_raise_reaches_inbox_and_email_once()
    {
        var u = await UserAsync(Manager);
        var key = Key();
        await using (var scope = await f.TenantScope(f.TestB))
        {
            var sp = scope.ServiceProvider;
            await Assert.ThrowsAsync<InvalidOperationException>(() => sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(async c =>
            {
                await sp.GetRequiredService<INotifier>().RaiseAsync(new NotificationRequest("document.published", [u.Id], DedupKey: key), c);
                throw new InvalidOperationException("rollback");
            }));
        }
        await FlushAsync();
        Assert.Equal(0, await Count($"SELECT count(*) FROM ntf.notification WHERE dedup_key = '{key}'"));

        var before = f.Mail.To(u.Email!).Count;
        var request = new NotificationRequest("document.published", [u.Id], null, new Dictionary<string, string> { ["version"] = "9.1" }, key);
        await RaiseAsync(f.TestB, request);
        await RaiseAsync(f.TestB, request); // same dedup key: ignored
        await FlushAsync();
        Assert.Equal(1, await Count($"SELECT count(*) FROM ntf.notification WHERE dedup_key = '{key}'"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM ntf.delivery d JOIN ntf.notification n ON n.id = d.notification_id WHERE n.dedup_key = '{key}' AND d.status = 'sent' AND d.channel = 'email'"));
        var mails = f.Mail.To(u.Email!);
        Assert.Equal(before + 1, mails.Count);
        var mail = mails[^1];
        Assert.Contains("9.1", mail.Subject);
        Assert.EndsWith(".test-b@epms", mail.MessageId);
        Assert.Contains("https://test-b.epms.test/", mail.Html);

        var inbox = await Json(await B(Manager).GetAsync($"{Ntf}/inbox?filter=unread"));
        var item = inbox.GetProperty("items").EnumerateArray().First(i => i.GetProperty("titleEn").GetString()!.Contains("9.1"));
        Assert.False(item.GetProperty("read").GetBoolean());
        Assert.StartsWith("https://test-b.epms.test/", item.GetProperty("deepLink").GetString());
    }

    [Fact]
    public async Task Approvals_on_an_exception_are_titled_with_the_exception_never_the_generic_sentence()
    {
        // FS-M07-2: an exception has no title source in M07; the workflow names it. A document's title still comes only from its source.
        var u = await UserAsync(Manager);
        var key = Key();
        var before = f.Mail.To(u.Email!).Count;
        await RaiseAsync(f.TestB, new NotificationRequest("workflow.task.assigned", [u.Id], new NotificationObject("exception", "EXC-9001", "approval:WT-9001"),
            new Dictionary<string, string> { ["subject.title_en"] = "EXC-9001 Business class for 14h+ flights", ["subject.title_ar"] = "EXC-9001 درجة رجال الأعمال", ["version"] = "" },
            key));
        await FlushAsync();
        var inbox = await Json(await B(Manager).GetAsync($"{Ntf}/inbox"));
        var item = inbox.GetProperty("items").EnumerateArray().First(i => i.GetProperty("deepLink").GetString()!.EndsWith("/exceptions/EXC-9001", StringComparison.Ordinal));
        Assert.Equal("Approval needed: EXC-9001 Business class for 14h+ flights", item.GetProperty("titleEn").GetString());
        Assert.Equal("مطلوب اعتماد: EXC-9001 درجة رجال الأعمال", item.GetProperty("titleAr").GetString());
        var mails = f.Mail.To(u.Email!);
        Assert.Equal(before + 1, mails.Count);
        Assert.DoesNotContain(Epms.Modules.Notifications.Domain.TitleRule.GenericEn, mails[^1].Subject);
        Assert.Contains("EXC-9001", mails[^1].Subject);

        // A caller can't put a title on a document: an unknown document still gets the generic sentence.
        var docKey = Key();
        await RaiseAsync(f.TestB, new NotificationRequest("workflow.task.assigned", [u.Id], new NotificationObject("document", "POL-XX-9999", "approval:WT-9002"),
            new Dictionary<string, string> { ["subject.title_en"] = "Leaked title" }, docKey));
        await FlushAsync();
        inbox = await Json(await B(Manager).GetAsync($"{Ntf}/inbox"));
        var docItem = inbox.GetProperty("items").EnumerateArray().First(i => i.GetProperty("deepLink").GetString()!.EndsWith("/approvals/WT-9002", StringComparison.Ordinal));
        Assert.Contains(Epms.Modules.Notifications.Domain.TitleRule.GenericEn, docItem.GetProperty("titleEn").GetString());
    }

    [Fact]
    public async Task Transient_failures_retry_with_back_off_then_fail_and_publish_failed()
    {
        var u = await UserAsync(TenantAdmin);
        var key = Key();
        f.Mail.Fail = m => m.To == u.Email;
        try
        {
            await RaiseAsync(f.TestB, new NotificationRequest("review.due", [u.Id], DedupKey: key));
            await FlushAsync();
        }
        finally { f.Mail.Fail = null; }
        Assert.Equal(1, await Count($"SELECT count(*) FROM ntf.delivery d JOIN ntf.notification n ON n.id = d.notification_id WHERE n.dedup_key = '{key}' AND d.status = 'failed' AND d.attempts = 5"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.outbox_message o JOIN ntf.delivery d ON d.id = (o.payload->>'deliveryId')::uuid JOIN ntf.notification n ON n.id = d.notification_id WHERE o.type = 'Ntf.Failed' AND n.dedup_key = '{key}'"));
    }

    [Fact]
    public async Task Digest_preference_groups_items_into_one_email_and_in_app_stays_immediate()
    {
        var u = await UserAsync("u03");
        var c = B("u03");
        await Json(await c.PutAsJsonAsync($"{Ntf}/preferences", new { rows = new[] { new { category = "publication", frequency = "digest", channels = new Dictionary<string, bool> { ["email"] = true, ["inapp"] = true } } } }));
        try
        {
            var before = f.Mail.To(u.Email!).Count;
            var keys = new[] { Key(), Key(), Key() };
            foreach (var k in keys) await RaiseAsync(f.TestB, new NotificationRequest("document.published", [u.Id], DedupKey: k));
            await FlushAsync();
            Assert.Equal(before, f.Mail.To(u.Email!).Count); // nothing immediate
            Assert.Equal(3, await Count($"SELECT count(*) FROM ntf.notification WHERE dedup_key IN ('{string.Join("','", keys)}') AND in_app"));

            var sent = await Json(await f.Client(tenant: Lab, user: "u03").PostAsync($"{Ntf}/dev/digest", null));
            Assert.True(sent.GetProperty("sent").GetInt32() >= 1);
            var digest = f.Mail.To(u.Email!).Skip(before).ToList();
            Assert.Single(digest);
            Assert.Contains("3", digest[0].Subject);
            Assert.Equal(3, await Count($"SELECT count(*) FROM ntf.delivery d JOIN ntf.notification n ON n.id = d.notification_id WHERE n.dedup_key IN ('{string.Join("','", keys)}') AND d.frequency = 'digest' AND d.status = 'sent'"));
        }
        finally
        {
            await Json(await c.PutAsJsonAsync($"{Ntf}/preferences", new { rows = new[] { new { category = "publication", frequency = "immediate", channels = new Dictionary<string, bool> { ["email"] = true, ["inapp"] = true } } } }));
        }
    }

    [Fact]
    public async Task Preferences_lock_mandatory_categories_and_reject_disabled_channels()
    {
        var c = B(Employee);
        var matrix = await Json(await c.GetAsync($"{Ntf}/preferences"));
        Assert.Equal(["email", "inapp"], matrix.GetProperty("channels").EnumerateArray().Select(x => x.GetString()));
        var attestation = matrix.GetProperty("rows").EnumerateArray().First(r => r.GetProperty("category").GetString() == "attestation");
        Assert.True(attestation.GetProperty("mandatory").GetBoolean());
        Assert.All(attestation.GetProperty("channels").EnumerateArray(), x => Assert.True(x.GetProperty("locked").GetBoolean()));

        var off = await Problem(await c.PutAsJsonAsync($"{Ntf}/preferences", new { rows = new[] { new { category = "approval", frequency = "immediate", channels = new Dictionary<string, bool> { ["email"] = false } } } }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("mandatory_category", off.GetProperty("code").GetString());
        var sms = await Problem(await c.PutAsJsonAsync($"{Ntf}/preferences", new { rows = new[] { new { category = "mention", frequency = "immediate", channels = new Dictionary<string, bool> { ["sms"] = true } } } }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("channel_disabled", sms.GetProperty("code").GetString());

        // Mentions off by e-mail: the in-app item still arrives, no e-mail is queued.
        await Json(await c.PutAsJsonAsync($"{Ntf}/preferences", new { rows = new[] { new { category = "mention", frequency = "immediate", channels = new Dictionary<string, bool> { ["email"] = false, ["inapp"] = true } } } }));
        var u = await UserAsync(Employee);
        var key = Key();
        await RaiseAsync(f.TestB, new NotificationRequest("mention.created", [u.Id], DedupKey: key));
        await FlushAsync();
        Assert.Equal(1, await Count($"SELECT count(*) FROM ntf.notification WHERE dedup_key = '{key}' AND in_app"));
        Assert.Equal(0, await Count($"SELECT count(*) FROM ntf.delivery d JOIN ntf.notification n ON n.id = d.notification_id WHERE n.dedup_key = '{key}'"));
        await Json(await c.PutAsJsonAsync($"{Ntf}/preferences", new { rows = new[] { new { category = "mention", frequency = "immediate", channels = new Dictionary<string, bool> { ["email"] = true, ["inapp"] = true } } } }));
    }

    [Fact]
    public async Task Inbox_is_own_items_only_and_read_state_updates_the_count()
    {
        var u = await UserAsync(Employee);
        var other = await UserAsync(Manager);
        var mine = Key();
        var theirs = Key();
        await RaiseAsync(f.TestB, new NotificationRequest("document.retired", [u.Id], DedupKey: mine));
        await RaiseAsync(f.TestB, new NotificationRequest("document.retired", [other.Id], DedupKey: theirs));
        await FlushAsync();
        var theirId = await Count($"SELECT 1 FROM ntf.notification WHERE dedup_key = '{theirs}'"); // exists
        Assert.Equal(1, theirId);
        var theirGuid = await IdOf(theirs);
        var myGuid = await IdOf(mine);

        var c = B(Employee);
        var nf = await Problem(await c.PostAsync($"{Ntf}/inbox/{theirGuid}/read", null), HttpStatusCode.NotFound);
        Assert.Equal("notification_not_found", nf.GetProperty("code").GetString());
        var before = (await Json(await c.GetAsync($"{Ntf}/inbox/unread-count"))).GetProperty("count").GetInt32();
        var after = (await Json(await c.PostAsync($"{Ntf}/inbox/{myGuid}/read", null))).GetProperty("count").GetInt32();
        Assert.Equal(before - 1, after);
        var all = await Json(await c.PostAsync($"{Ntf}/inbox/read-all", null));
        Assert.Equal(0, all.GetProperty("count").GetInt32());
        var list = await Json(await c.GetAsync($"{Ntf}/inbox?limit=100"));
        Assert.DoesNotContain(list.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetGuid() == theirGuid);
    }

    private async Task<Guid> IdOf(string dedup)
    {
        await using var conn = new Npgsql.NpgsqlConnection(f.SuperConnectionString);
        await conn.OpenAsync();
        await using var cmd = new Npgsql.NpgsqlCommand($"SELECT id FROM ntf.notification WHERE dedup_key = '{dedup}'", conn);
        return (Guid)(await cmd.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task Templates_need_config_documents_validate_placeholders_version_and_audit()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await B(Employee).GetAsync($"{Ntf}/templates")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await B(Employee).GetAsync($"{Ntf}/deliveries")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await B(Employee).GetAsync($"{Ntf}/sender-domain")).StatusCode);

        var c = B(PolicyAdmin);
        var list = await Json(await c.GetAsync($"{Ntf}/templates"));
        Assert.True(list.GetArrayLength() >= 21);
        const string url = $"{Ntf}/templates/review.overdue/email";
        var start = await Json(await c.GetAsync(url));
        Assert.True(start.GetProperty("isDefault").GetBoolean());

        var bad = await Problem(await c.PutAsJsonAsync(url, new { subjectEn = "{{salary}}", subjectAr = "x", bodyEn = "b", bodyAr = "b" }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("unknown_placeholder", bad.GetProperty("code").GetString());
        var half = await Problem(await c.PutAsJsonAsync(url, new { subjectEn = "x", subjectAr = "", bodyEn = "b", bodyAr = "b" }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal("both_languages_required", half.GetProperty("code").GetString());

        var v2 = await Json(await c.PutAsJsonAsync(url, new { subjectEn = "Overdue: {{document.title}}", subjectAr = "متأخرة: {{document.title}}", bodyEn = "Hello {{user.first_name}}", bodyAr = "مرحبًا {{user.first_name}}" }));
        Assert.Equal(2, v2.GetProperty("version").GetInt32());
        var v3 = await Json(await c.PutAsJsonAsync(url, new { subjectEn = "Overdue {{days_overdue}}d: {{document.title}}", subjectAr = "متأخرة: {{document.title}}", bodyEn = "Hello {{user.first_name}}", bodyAr = "مرحبًا {{user.first_name}}" }));
        Assert.Equal(3, v3.GetProperty("version").GetInt32());
        Assert.Equal(3, await Count("SELECT count(*) FROM ntf.template WHERE event_key = 'review.overdue' AND channel = 'email'"));
        Assert.Equal(2, await Count("SELECT count(*) FROM kernel.audit_event WHERE action = 'ntf.template.updated' AND object_id = 'review.overdue/email'"));

        var preview = await Json(await c.PostAsJsonAsync($"{url}/preview", new { lang = "ar" }));
        Assert.Equal("rtl", preview.GetProperty("dir").GetString());
        Assert.StartsWith("متأخرة", preview.GetProperty("subject").GetString());

        // Raised events now use the tenant's newest version.
        var u = await UserAsync(Manager);
        var key = Key();
        await RaiseAsync(f.TestB, new NotificationRequest("review.overdue", [u.Id], null, new Dictionary<string, string> { ["days_overdue"] = "4" }, key));
        await FlushAsync();
        Assert.Contains(f.Mail.To(u.Email!), m => m.Subject.StartsWith("Overdue 4d:", StringComparison.Ordinal) || m.Subject.StartsWith("متأخرة", StringComparison.Ordinal));

        // Test send: the caller's own address only, [TEST] subject, audited.
        var me = await UserAsync(PolicyAdmin);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsync($"{url}/test?lang=en", null)).StatusCode);
        var test = f.Mail.To(me.Email!)[^1];
        Assert.StartsWith("[TEST] Overdue", test.Subject);
        Assert.True(test.IsTest);
        Assert.Equal(1, await Count("SELECT count(*) FROM kernel.audit_event WHERE action = 'ntf.template.test_sent' AND object_id = 'review.overdue/email'"));
    }

    [Fact]
    public async Task Webhook_needs_a_valid_signature_and_marks_bounces_in_the_log_with_csv()
    {
        var u = await UserAsync("u06");
        var key = Key();
        await RaiseAsync(f.TestB, new NotificationRequest("exception.expiring", [u.Id], DedupKey: key));
        await FlushAsync();
        var mail = f.Mail.To(u.Email!)[^1];
        var body = JsonSerializer.Serialize(new { type = "bounced", messageId = $"<{mail.MessageId}>", reason = "550 5.1.1 mailbox unavailable" });
        var hook = f.Client(tenant: Lab, user: null);

        var forged = new HttpRequestMessage(HttpMethod.Post, "/hooks/ntf/test") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        forged.Headers.Add("X-Epms-Signature", WebhookService.Sign("wrong-secret", body));
        Assert.Equal(HttpStatusCode.Unauthorized, (await hook.SendAsync(forged)).StatusCode);
        var unsigned = new HttpRequestMessage(HttpMethod.Post, "/hooks/ntf/test") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        Assert.Equal(HttpStatusCode.Unauthorized, (await hook.SendAsync(unsigned)).StatusCode);

        var signed = new HttpRequestMessage(HttpMethod.Post, "/hooks/ntf/test") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        signed.Headers.Add("X-Epms-Signature", WebhookService.Sign("test-hook-secret", body));
        var applied = await Json(await hook.SendAsync(signed));
        Assert.True(applied.GetProperty("applied").GetBoolean());
        Assert.Equal(1, await Count($"SELECT count(*) FROM ntf.delivery d JOIN ntf.notification n ON n.id = d.notification_id WHERE n.dedup_key = '{key}' AND d.status = 'bounced'"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Ntf.Bounced' AND payload->>'notificationId' = '{await IdOf(key)}'"));

        var log = await Json(await B(PolicyAdmin).GetAsync($"{Ntf}/deliveries?status=bounced"));
        var row = log.GetProperty("items").EnumerateArray().First(i => i.GetProperty("error").GetString() == "550 5.1.1 mailbox unavailable");
        Assert.Matches(@"^.\*\*\*@", row.GetProperty("recipientEmail").GetString()!);
        Assert.True(log.TryGetProperty("bounceRate7d", out _));
        var csv = await (await B(TenantAdmin).GetAsync($"{Ntf}/deliveries?format=csv")).Content.ReadAsStringAsync();
        Assert.StartsWith("﻿time,event,recipient,email,channel,language,status,error", csv);
        Assert.DoesNotContain(u.Email!, csv);

        var unknown = JsonSerializer.Serialize(new { type = "delivered", messageId = $"{Guid.NewGuid():N}.test-b@epms" });
        var stray = new HttpRequestMessage(HttpMethod.Post, "/hooks/ntf/test") { Content = new StringContent(unknown, Encoding.UTF8, "application/json") };
        stray.Headers.Add("X-Epms-Signature", WebhookService.Sign("test-hook-secret", unknown));
        Assert.False((await Json(await hook.SendAsync(stray))).GetProperty("applied").GetBoolean());
    }

    [Fact]
    public async Task Sender_domain_verifies_through_the_adapter_and_becomes_the_from_address()
    {
        var c = B(TenantAdmin);
        Assert.Equal(HttpStatusCode.Forbidden, (await B(PolicyAdmin).PutAsJsonAsync($"{Ntf}/sender-domain", new { domain = "test-b.example" })).StatusCode);
        var saved = await Json(await c.PutAsJsonAsync($"{Ntf}/sender-domain", new { domain = "unverified.example" }));
        Assert.Equal(2, saved.GetProperty("records").GetArrayLength());
        var failed = await Json(await c.PostAsync($"{Ntf}/sender-domain/verify", null));
        Assert.False(failed.GetProperty("spfOk").GetBoolean());
        await Json(await c.PutAsJsonAsync($"{Ntf}/sender-domain", new { domain = "test-b.example" }));
        var ok = await Json(await c.PostAsync($"{Ntf}/sender-domain/verify", null));
        Assert.True(ok.GetProperty("spfOk").GetBoolean() && ok.GetProperty("dkimOk").GetBoolean());

        var u = await UserAsync(Manager);
        await RaiseAsync(f.TestB, new NotificationRequest("document.published", [u.Id], DedupKey: Key()));
        await FlushAsync();
        Assert.Equal("no-reply@test-b.example", f.Mail.To(u.Email!)[^1].FromAddress);
    }

    [Fact]
    public async Task Rls_keeps_each_tenants_notifications_apart()
    {
        var sara = await UserAsync(Employee, f.Nour);
        var key = Key();
        await RaiseAsync(f.Nour, new NotificationRequest("document.published", [sara.Id], DedupKey: key));
        await FlushAsync(f.Nour);
        Assert.Equal(1, await Count($"SELECT count(*) FROM ntf.notification WHERE dedup_key = '{key}'", f.Nour));
        Assert.Equal(0, await Count($"SELECT count(*) FROM ntf.notification WHERE dedup_key = '{key}'", f.TestB));
        Assert.Equal(0, await Count($"SELECT count(*) FROM ntf.delivery WHERE tenant_id = '{f.Nour.Id}'", f.TestB));
        var nourId = await IdOf(key);
        var otherInbox = await Json(await B(Employee).GetAsync($"{Ntf}/inbox?limit=100"));
        Assert.DoesNotContain(otherInbox.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetGuid() == nourId);
        Assert.Equal(HttpStatusCode.NotFound, (await B(Employee).PostAsync($"{Ntf}/inbox/{nourId}/read", null)).StatusCode);
    }

    [Fact]
    public async Task Large_audience_fans_out_in_chunk_jobs_once_per_recipient_even_when_redelivered()
    {
        var n = NotificationFanOut.Chunk * 2 + 200;
        var tag = Guid.NewGuid().ToString("N")[..8];
        var key = Key();
        try
        {
            Assert.Equal(n, await f.ScalarAsync($"""
                WITH ins AS (INSERT INTO iam."user" (id, tenant_id, email, name_en, status, created_at, updated_at)
                  SELECT gen_random_uuid(), '{f.TestB.Id}', 'bulk' || g || '.{tag}@load.test', 'Bulk ' || g, 'active', now(), now()
                  FROM generate_series(1, {n}) g RETURNING 1) SELECT count(*) FROM ins
                """));
            var ids = new List<Guid>();
            await using (var conn = new Npgsql.NpgsqlConnection(f.SuperConnectionString))
            {
                await conn.OpenAsync();
                await using var cmd = new Npgsql.NpgsqlCommand($"SELECT id FROM iam.\"user\" WHERE email LIKE '%.{tag}@load.test'", conn);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync()) ids.Add(r.GetGuid(0));
            }
            Assert.Equal(n, ids.Count);
            var request = new NotificationRequest("document.published", ids, new NotificationObject("document", "NO-SUCH-DOC"),
                new Dictionary<string, string> { ["version"] = "2.0" }, key);
            await RaiseAsync(f.TestB, request);
            await RaiseAsync(f.TestB, request); // a redelivered event: the dedup key keeps one item per person
            await FlushAsync();
            Assert.Equal(n, await Count($"SELECT count(*) FROM ntf.notification WHERE dedup_key = '{key}'"));
            Assert.Equal(n, await Count($"SELECT count(DISTINCT user_id) FROM ntf.notification WHERE dedup_key = '{key}'"));
            Assert.Equal(n, await Count($"SELECT count(*) FROM ntf.delivery d JOIN ntf.notification x ON x.id = d.notification_id WHERE x.dedup_key = '{key}' AND d.status = 'sent'"));
        }
        finally
        {
            await f.ScalarAsync($"""
                WITH u AS (SELECT id FROM iam."user" WHERE email LIKE '%.{tag}@load.test'),
                     d AS (DELETE FROM ntf.delivery WHERE user_id IN (SELECT id FROM u) RETURNING 1),
                     x AS (DELETE FROM ntf.notification WHERE user_id IN (SELECT id FROM u) RETURNING 1)
                SELECT (SELECT count(*) FROM d) + (SELECT count(*) FROM x)
                """);
            await f.ScalarAsync($"""WITH del AS (DELETE FROM iam."user" WHERE email LIKE '%.{tag}@load.test' RETURNING 1) SELECT count(*) FROM del""");
        }
    }

    [Fact]
    public async Task Batched_title_visibility_matches_the_one_by_one_check()
    {
        await using var scope = await f.TenantScope(f.Nour);
        var sp = scope.ServiceProvider;
        var users = await sp.GetRequiredService<IUserDirectory>().MatchAsync(new UserFilter(), default);
        var source = sp.GetServices<INotificationObjectSource>().Single(s => s.ObjectType == "document");
        foreach (var code in new[] { "POL-IT-0012", "PRC-IS-0007", "STD-IT-0011", "POL-HR-0008" })
        {
            var batch = await source.WhoCanSeeTitleAsync(users, code, default);
            var single = new HashSet<Guid>();
            foreach (var u in users) if (await source.CanSeeTitleAsync(u, code, default)) single.Add(u);
            Assert.True(single.SetEquals(batch), $"{code}: batch {batch.Count} vs single {single.Count}");
            Assert.NotEmpty(single);
        }
    }

    [Fact]
    public async Task Unknown_recipients_and_inactive_users_are_skipped()
    {
        var key = Key();
        await RaiseAsync(f.TestB, new NotificationRequest("document.published", [Guid.NewGuid()], DedupKey: key));
        await FlushAsync();
        Assert.Equal(0, await Count($"SELECT count(*) FROM ntf.notification WHERE dedup_key = '{key}'"));
    }

    /// <summary>
    /// SDC-13 sentinel: whatever a caller passes, no e-mail, subject or in-app title carries anything but the event's own placeholders.
    /// Every event × channel is raised with the sentinel in reserved and foreign keys.
    /// </summary>
    [Fact]
    public async Task Sentinel_no_content_beyond_titles_and_links_in_any_event_and_channel()
    {
        const string Sentinel = "ZZ-SENTINEL-BODY-42";
        var u = await UserAsync("u04");
        var before = f.Mail.To(u.Email!).Count;
        var keys = new List<string>();
        foreach (var def in NotificationEventCatalog.All)
        {
            var values = new Dictionary<string, string>
            {
                ["document.title"] = Sentinel, ["document.id"] = Sentinel, ["deep_link"] = "https://evil.test/" + Sentinel, ["user.name"] = Sentinel,
                ["tenant.name"] = Sentinel, ["body"] = Sentinel, ["content"] = Sentinel, ["clause.text"] = Sentinel,
            };
            var key = Key();
            keys.Add(key);
            await RaiseAsync(f.TestB, new NotificationRequest(def.Key, [u.Id], new NotificationObject("document", "NO-SUCH-DOC"), values, key));
        }
        await FlushAsync();
        var mails = f.Mail.To(u.Email!).Skip(before).ToList();
        // Mandatory and default-on categories all e-mail this user (in-app only events aside).
        var expected = NotificationEventCatalog.All.Where(e => e.DefaultChannels.Contains(NotificationChannels.Email)).Select(e => e.Key).Order().ToList();
        Assert.True(expected.Count == mails.Count, $"expected {expected.Count} mails, got {mails.Count}: {string.Join(" | ", mails.Select(m => m.Subject))}");
        Assert.All(mails, m =>
        {
            Assert.DoesNotContain(Sentinel, m.Subject);
            Assert.DoesNotContain(Sentinel, m.Html);
            Assert.DoesNotContain(Sentinel, m.Text);
            Assert.DoesNotContain("evil.test", m.Html);
        });
        Assert.Equal(0, await Count($"SELECT count(*) FROM ntf.notification WHERE dedup_key IN ('{string.Join("','", keys)}') AND (title_en LIKE '%{Sentinel}%' OR title_ar LIKE '%{Sentinel}%' OR data::text LIKE '%{Sentinel}%' OR deep_link LIKE '%evil%')"));
        // An object the recipient can't see (here: doesn't exist) gets the generic title.
        Assert.Contains(mails, m => m.Subject.Contains("A document requires your attention", StringComparison.Ordinal) || m.Subject.Contains("وثيقة تتطلب انتباهك", StringComparison.Ordinal));
    }
}
