using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Modules.Versions.Application;
using Epms.Modules.Versions.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M05 integration: the seeded POL-IT-0012 history and who sees which version (VER-06), compare (VER-03), database immutability as the
/// application role (SDC-04), the state machine end to end (submit → approve with hash → publish → supersede), restore (VER-05),
/// concurrent publish, the nightly hash check and the published content provider.
/// </summary>
[Collection("epms")]
public sealed class VerTests(EpmsFixture f)
{
    private const string Author = "u03", CoAuthor = "u19", Employee = "u01", Compliance = "u06", Auditor = "u07", PolicyAdmin = "u05";
    private const string Ver = "/api/v1/ver";

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private static async Task<string> Code(HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

    private async Task<Guid> DocumentIdAsync(string code, string tenant = "nour") =>
        (await f.Client(tenant: tenant, user: Author).GetFromJsonAsync<JsonElement>($"/api/v1/lib/documents/{code}")).GetProperty("document").GetProperty("id").GetGuid();

    private async Task<Dictionary<string, JsonElement>> VersionsAsync(string code, string user, string tenant = "nour")
    {
        var list = await Json(await f.Client(tenant: tenant, user: user).GetAsync($"{Ver}/documents/{await DocumentIdAsync(code, tenant)}/versions"));
        return list.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("version").GetProperty("displayLabel").GetString()!, i => i.GetProperty("version"));
    }

    private static Guid Id(JsonElement v) => v.GetProperty("id").GetGuid();

    [Fact]
    public async Task The_seeded_history_is_listed_newest_first_with_class_summary_and_hash()
    {
        var list = await Json(await f.Client(user: Author).GetAsync($"{Ver}/documents/{await DocumentIdAsync("POL-IT-0012")}/versions"));
        var items = list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("version")).ToList();
        Assert.Equal(["v4.0", "v3.1", "v3.0", "v2.0", "v1.0"], items.Select(v => v.GetProperty("displayLabel").GetString()));
        Assert.Equal(["in_review", "published", "superseded", "superseded", "archived"], items.Select(v => v.GetProperty("status").GetString()));
        Assert.Equal(["major", "minor", "major", "major", "major"], items.Select(v => v.GetProperty("changeClass").GetString()));
        Assert.Equal("Clarified limited personal use; editorial fixes.", items[1].GetProperty("changeSummaryEn").GetString());
        Assert.All(items, v => Assert.Equal(64, v.GetProperty("contentHash").GetString()!.Length));
        Assert.True(items[0].GetProperty("whatChangedAiSourced").GetBoolean());
        Assert.True(items[0].GetProperty("whatChangedConfirmed").GetBoolean());
        Assert.Equal(Id(items[1]), items[0].GetProperty("basedOnVersionId").GetGuid());
        Assert.Equal(2, items[0].GetProperty("editors").GetArrayLength()); // Noura and Saad, for M08's SoD check
        Assert.Equal("Saad Al-Qarni", list.GetProperty("items")[2].GetProperty("author").GetProperty("nameEn").GetString());
    }

    [Fact]
    public async Task Prior_versions_follow_VER_06_and_invisible_versions_answer_404()
    {
        var all = await VersionsAsync("POL-IT-0012", Author);
        var v30 = Id(all["v3.0"]);
        // Employee: published only; a superseded version doesn't exist for her.
        Assert.Equal(["v3.1"], (await VersionsAsync("POL-IT-0012", Employee)).Keys);
        var r = await f.Client(user: Employee).GetAsync($"{Ver}/versions/{v30}");
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal("version_not_found", await Code(r));
        // Auditor (audit.view) and Compliance (doc.view_drafts all) see the whole history, including the version in review.
        Assert.Equal(5, (await VersionsAsync("POL-IT-0012", Auditor)).Count);
        Assert.Equal(5, (await VersionsAsync("POL-IT-0012", Compliance)).Count);

        // The type's prior_versions_visible lets every reader see superseded versions (never drafts or versions in review).
        await f.ScalarAsync($"UPDATE adm.document_type SET prior_versions_visible = true WHERE tenant_id = '{f.Nour.Id}' AND code = 'POL'");
        try
        {
            Assert.Equal(["v3.1", "v3.0", "v2.0", "v1.0"], (await VersionsAsync("POL-IT-0012", Employee)).Keys);
            Assert.Equal(HttpStatusCode.OK, (await f.Client(user: Employee).GetAsync($"{Ver}/versions/{v30}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await f.Client(user: Employee).GetAsync($"{Ver}/versions/{Id(all["v4.0"])}")).StatusCode);
        }
        finally
        {
            await f.ScalarAsync($"UPDATE adm.document_type SET prior_versions_visible = false WHERE tenant_id = '{f.Nour.Id}' AND code = 'POL'");
        }
    }

    [Fact]
    public async Task Compare_shows_the_v4_changes_in_both_languages_and_refuses_bad_pairs()
    {
        var all = await VersionsAsync("POL-IT-0012", Author);
        var (a, b) = (Id(all["v3.1"]), Id(all["v4.0"]));
        var c = f.Client(user: Author);
        var en = await Json(await c.GetAsync($"{Ver}/compare?a={a}&b={b}&lang=en"));
        Assert.Equal("clauses", en.GetProperty("mode").GetString());
        var s = en.GetProperty("summary");
        Assert.Equal((1, 0, 2, 0), (s.GetProperty("added").GetInt32(), s.GetProperty("removed").GetInt32(), s.GetProperty("modified").GetInt32(), s.GetProperty("moved").GetInt32()));
        var changed = en.GetProperty("clauses").EnumerateArray().Where(x => x.GetProperty("change").GetString() != "unchanged")
            .ToDictionary(x => x.GetProperty("stableKey").GetString()!, x => x);
        Assert.Equal(["c3-2", "c3-5", "c3-6"], changed.Keys.Order());
        Assert.Equal("added", changed["c3-5"].GetProperty("change").GetString());
        var tokens = changed["c3-6"].GetProperty("tokens").EnumerateArray().Where(t => t.GetProperty("op").GetString() != "eq")
            .Select(t => (t.GetProperty("op").GetString(), t.GetProperty("text").GetString())).ToList();
        Assert.Equal([("del", "2 hours"), ("ins", "1 hour")], tokens);

        var ar = await Json(await c.GetAsync($"{Ver}/compare?a={a}&b={b}&lang=ar"));
        var arTokens = ar.GetProperty("clauses").EnumerateArray().First(x => x.GetProperty("stableKey").GetString() == "c3-6")
            .GetProperty("tokens").EnumerateArray().Where(t => t.GetProperty("op").GetString() != "eq").Select(t => t.GetProperty("text").GetString()).ToList();
        Assert.Equal(["ساعتين", "ساعة واحدة"], arTokens);

        // Only pairs of frozen versions are cached (v4.0 can still go back to draft); the cached answer is the same.
        Assert.Equal(0, await f.ScalarAsync($"SELECT count(*) FROM ver.diff_cache WHERE b_id = '{b}'"));
        var v30 = Id(all["v3.0"]);
        var first = (await Json(await c.GetAsync($"{Ver}/compare?a={v30}&b={a}&lang=en"))).GetRawText();
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM ver.diff_cache WHERE a_id = '{v30}' AND b_id = '{a}' AND language = 'en'"));
        Assert.Equal(first, (await Json(await c.GetAsync($"{Ver}/compare?a={v30}&b={a}&lang=en"))).GetRawText());

        var other = Id((await VersionsAsync("POL-HR-0003", Author))["v5.0"]);
        var r = await c.GetAsync($"{Ver}/compare?a={a}&b={other}&lang=en");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode);
        Assert.Equal("different_documents", await Code(r));
        // A version the caller can't see is not found, whatever the other side is.
        Assert.Equal(HttpStatusCode.NotFound, (await f.Client(user: Employee).GetAsync($"{Ver}/compare?a={Id(all["v3.0"])}&b={a}&lang=en")).StatusCode);
    }

    private async Task<string> AppSqlErrorAsync(string sql)
    {
        try
        {
            await f.ScalarAsync(sql, f.Nour.Id, f.AppConnectionString);
            return "";
        }
        catch (PostgresException e) { return e.MessageText; }
    }

    [Fact]
    public async Task Frozen_versions_and_their_content_cannot_be_changed_even_with_the_application_credentials()
    {
        var all = await VersionsAsync("POL-IT-0012", Author);
        var v31 = Id(all["v3.1"]);
        var v40 = Id(all["v4.0"]);
        Assert.StartsWith("immutable_version", await AppSqlErrorAsync($"UPDATE ver.document_version SET change_summary_en = 'x' WHERE id = '{v31}'"));
        Assert.StartsWith("immutable_version", await AppSqlErrorAsync($"UPDATE ver.document_version SET content_hash = '\\x00' WHERE id = '{v31}'"));
        Assert.StartsWith("immutable_version", await AppSqlErrorAsync($"UPDATE ver.document_version SET effective_date = '2020-01-01' WHERE id = '{v31}'"));
        Assert.StartsWith("immutable_version", await AppSqlErrorAsync($"DELETE FROM ver.document_version WHERE id = '{v31}'"));
        Assert.StartsWith("invalid_version_transition", await AppSqlErrorAsync($"UPDATE ver.document_version SET status = 'draft' WHERE id = '{v31}'"));
        Assert.NotEqual("", await AppSqlErrorAsync("TRUNCATE ver.document_version")); // no grant, and the trigger behind it
        foreach (var v in new[] { v31, v40 }) // in review is read-only too
        {
            Assert.StartsWith("immutable_version", await AppSqlErrorAsync($"UPDATE aut.content_variant SET content_json = '{{}}' WHERE version_id = '{v}'"));
            Assert.StartsWith("immutable_version", await AppSqlErrorAsync($"UPDATE aut.clause SET text_plain = 'x' WHERE variant_id IN (SELECT id FROM aut.content_variant WHERE version_id = '{v}')"));
            Assert.StartsWith("immutable_version", await AppSqlErrorAsync($"DELETE FROM aut.clause WHERE variant_id IN (SELECT id FROM aut.content_variant WHERE version_id = '{v}')"));
        }
        Assert.StartsWith("immutable_version", await AppSqlErrorAsync($"DELETE FROM aut.attachment WHERE version_id = '{v40}'"));
        Assert.StartsWith("immutable_version", await AppSqlErrorAsync(
            $"INSERT INTO aut.attachment (id, tenant_id, version_id, file_id, kind, sort, added_at) VALUES (gen_random_uuid(), '{f.Nour.Id}', '{v31}', gen_random_uuid(), 'other', 9, now())"));
        // A draft stays editable.
        var draft = (await VersionsAsync("POL-IT-0015", Author)).Values.Single();
        Assert.Equal("", await AppSqlErrorAsync($"UPDATE aut.clause SET text_plain = text_plain WHERE variant_id IN (SELECT id FROM aut.content_variant WHERE version_id = '{Id(draft)}')"));
        // A second published version of a document is refused by the partial unique index.
        Assert.Contains("document_version_one_published", await AppSqlErrorAsync(
            $"INSERT INTO ver.document_version (id, tenant_id, document_id, status, provisional_label, author_id, created_at) " +
            $"SELECT gen_random_uuid(), tenant_id, document_id, 'published', 'x', author_id, now() FROM ver.document_version WHERE id = '{v31}'"));
    }

    // Lifecycle tests publish new documents: they run in "test-b" so the "nour" demo library keeps its exact counts for other tests.
    private const string Lab = "test-b";
    private HttpClient B(string user) => f.Client(tenant: Lab, user: user);

    private async Task<(Guid DocumentId, Guid VersionId, string Code)> NewDocumentAsync(string title)
    {
        // "test-b" has no demo configuration: give it one category and one department (idempotent).
        var t = f.TestB.Id;
        await f.ScalarAsync($"INSERT INTO adm.category (id, tenant_id, key, name_en, name_ar, created_at, updated_at) SELECT gen_random_uuid(), '{t}', 'ver-lab', 'Versions lab', 'مختبر الإصدارات', now(), now() WHERE NOT EXISTS (SELECT 1 FROM adm.category WHERE tenant_id = '{t}' AND key = 'ver-lab')");
        await f.ScalarAsync($"INSERT INTO adm.org_unit (id, tenant_id, code, name_en, name_ar, created_at, updated_at) SELECT gen_random_uuid(), '{t}', 'VLAB', 'Versions lab', 'مختبر الإصدارات', now(), now() WHERE NOT EXISTS (SELECT 1 FROM adm.org_unit WHERE tenant_id = '{t}' AND code = 'VLAB')");
        var catalog = await B(Author).GetFromJsonAsync<JsonElement>("/api/v1/lib/catalog");
        var category = catalog.GetProperty("categories").EnumerateArray().First(c => c.GetProperty("key").GetString() == "ver-lab").GetProperty("id").GetGuid();
        const string department = "VLAB";
        var created = await Json(await B(Author).PostAsJsonAsync("/api/v1/aut/drafts", new
        {
            typeCode = "POL", start = "template",
            meta = new { titleEn = title, titleAr = "سياسة اختبار الإصدارات", categoryId = category, departmentCode = department, classification = "internal", masterLanguage = "en" },
        }));
        return (created.GetProperty("documentId").GetGuid(), created.GetProperty("versionId").GetGuid(), created.GetProperty("code").GetString()!);
    }

    private Task<HttpResponseMessage> ChangeInfoAsync(string user, Guid versionId, string? cls, string? summaryEn, string? whatChanged = null, string? ai = null, bool confirm = false) =>
        B(user).PutAsJsonAsync($"{Ver}/versions/{versionId}/change-info",
            new { changeClass = cls, summaryEn, summaryAr = (string?)null, whatChangedEn = whatChanged, whatChangedAr = (string?)null, whatChangedAiInteractionId = ai, whatChangedConfirmed = confirm });

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = await f.TenantScope(f.TestB);
        return await work(scope.ServiceProvider);
    }

    private static async Task<EpmsProblemException> RefusedAsync(Func<Task> work) => await Assert.ThrowsAnyAsync<EpmsProblemException>(work);

    [Fact]
    public async Task A_version_goes_from_draft_to_published_and_the_next_one_supersedes_it_then_an_old_one_is_restored()
    {
        var (docId, v1, code) = await NewDocumentAsync("Version Lifecycle Policy");
        Assert.Equal("v0.1 draft", (await Json(await B(Author).GetAsync($"{Ver}/versions/{v1}"))).GetProperty("version").GetProperty("displayLabel").GetString());

        // Change info: only the draft's authors or editors; 2000 characters at most.
        Assert.Equal(HttpStatusCode.Forbidden, (await ChangeInfoAsync(Auditor, v1, "major", "x")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ChangeInfoAsync(Author, v1, "major", new string('x', 2001))).StatusCode);

        // Submit checks: summary in the master language, a major first version, AI notes confirmed.
        var noSummary = await RefusedAsync(() => InScopeAsync(sp => sp.GetRequiredService<IVersionLifecycle>().SubmitAsync(v1, default)));
        Assert.Equal("change_class_required", noSummary.Code);
        await Json(await ChangeInfoAsync(Author, v1, "minor", null));
        Assert.Equal("change_summary_required", (await RefusedAsync(() => InScopeAsync(sp => sp.GetRequiredService<IVersionLifecycle>().SubmitAsync(v1, default)))).Code);
        await Json(await ChangeInfoAsync(Author, v1, "minor", "First issue."));
        Assert.Equal("first_version_must_be_major", (await RefusedAsync(() => InScopeAsync(sp => sp.GetRequiredService<IVersionLifecycle>().SubmitAsync(v1, default)))).Code);
        var aiNote = await Json(await ChangeInfoAsync(Author, v1, "major", "First issue.", "New policy.", "ai-1"));
        Assert.True(aiNote.GetProperty("whatChangedAiSourced").GetBoolean());
        Assert.False(aiNote.GetProperty("whatChangedConfirmed").GetBoolean());
        Assert.Equal("what_changed_unconfirmed", (await RefusedAsync(() => InScopeAsync(sp => sp.GetRequiredService<IVersionLifecycle>().SubmitAsync(v1, default)))).Code);
        Assert.True((await Json(await ChangeInfoAsync(Author, v1, "major", "First issue.", "New policy.", "ai-1", confirm: true))).GetProperty("whatChangedConfirmed").GetBoolean());

        var submitted = await InScopeAsync(sp => sp.GetRequiredService<IVersionLifecycle>().SubmitAsync(v1, default));
        Assert.Equal(("in_review", "1.0", "v1.0", 1), (submitted.Status, submitted.Label, submitted.DisplayLabel, submitted.SubmitCount));
        Assert.Equal(64, submitted.ContentHash!.Length);
        Assert.Contains(submitted.Editors, e => e != Guid.Empty);
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE action = 'ver.version.submitted' AND object_id = '{code}' AND after->>'hash' = '{submitted.ContentHash}'", f.TestB.Id, f.AppConnectionString));
        Assert.Equal(HttpStatusCode.Conflict, (await ChangeInfoAsync(Author, v1, "major", "late")).StatusCode);
        Assert.Equal("invalid_version_transition", (await RefusedAsync(() => InScopeAsync(sp => sp.GetRequiredService<IVersionLifecycle>().MarkPublishedAsync(v1, new DateOnly(2026, 12, 1), default)))).Code);

        // Approve verifies the hash: a stale expectation is refused and audited, the right one passes.
        var mismatch = await RefusedAsync(() => InScopeAsync(sp => sp.GetRequiredService<IVersionLifecycle>().ApproveAsync(v1, Guid.NewGuid(), new string('0', 64), default)));
        Assert.Equal((409, "hash_mismatch"), (mismatch.Status, mismatch.Code));
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE action = 'ver.hash_mismatch' AND object_id = '{code}'", f.TestB.Id, f.AppConnectionString));
        var approved = await InScopeAsync(sp => sp.GetRequiredService<IVersionLifecycle>().ApproveAsync(v1, Guid.NewGuid(), submitted.ContentHash!, default));
        Assert.Equal("approved", approved.Status);

        var published = await InScopeAsync(sp => sp.GetRequiredService<IVersionLifecycle>().MarkPublishedAsync(v1, new DateOnly(2026, 12, 1), default));
        Assert.Null(published.SupersededVersionId);
        var doc = (await B(Author).GetFromJsonAsync<JsonElement>($"/api/v1/lib/documents/{code}")).GetProperty("document");
        Assert.Equal(("published", "1.0"), (doc.GetProperty("status").GetString(), doc.GetProperty("versionLabel").GetString()));

        // Next version: a minor change counts from 1.0; publishing it supersedes 1.0 in the same transaction.
        var v2 = (await Json(await B(Author).PostAsync($"/api/v1/aut/documents/{docId}/new-draft", null))).GetProperty("versionId").GetGuid();
        var next = await Json(await B(Author).GetAsync($"{Ver}/versions/{v2}"));
        Assert.Equal(v1, next.GetProperty("version").GetProperty("basedOnVersionId").GetGuid());
        await Json(await ChangeInfoAsync(Author, v2, "minor", "Editorial fixes."));
        var s2 = await InScopeAsync(sp => sp.GetRequiredService<IVersionLifecycle>().SubmitAsync(v2, default));
        Assert.Equal("1.1", s2.Label);
        await InScopeAsync(sp => sp.GetRequiredService<IVersionLifecycle>().ApproveAsync(v2, Guid.NewGuid(), s2.ContentHash!, default));
        var p2 = await InScopeAsync(sp => sp.GetRequiredService<IVersionLifecycle>().MarkPublishedAsync(v2, new DateOnly(2026, 12, 5), default));
        Assert.Equal(v1, p2.SupersededVersionId);
        var history = await VersionsAsync(code, Author, Lab);
        Assert.Equal(("published", "superseded"), (history["v1.1"].GetProperty("status").GetString(), history["v1.0"].GetProperty("status").GetString()));

        // Restore v1.0: a non-owner author is refused; the owner gets a draft with the same keys, based on v1.1, under revision.
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Client(tenant: Lab, user: "u02", roles: "author").PostAsync($"{Ver}/versions/{v1}/restore", null)).StatusCode); // an author who doesn't own it
        var restored = await Json(await B(Author).PostAsync($"{Ver}/versions/{v1}/restore", null));
        var draft = restored.GetProperty("draft");
        Assert.Equal(v1, draft.GetProperty("restoredFromVersionId").GetGuid());
        Assert.Equal(v2, draft.GetProperty("basedOnVersionId").GetGuid());
        var keysOld = await KeysAsync(v1);
        Assert.NotEmpty(keysOld);
        Assert.Equal(keysOld, await KeysAsync(draft.GetProperty("id").GetGuid()));
        doc = (await B(Author).GetFromJsonAsync<JsonElement>($"/api/v1/lib/documents/{code}")).GetProperty("document");
        Assert.Equal("under_revision", doc.GetProperty("status").GetString());
        var again = await B(Author).PostAsync($"{Ver}/versions/{v1}/restore", null);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("draft_exists", await Code(again));
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE action = 'ver.version.restored' AND object_id = '{code}'", f.TestB.Id, f.AppConnectionString));
    }

    private async Task<List<string>> KeysAsync(Guid versionId)
    {
        await using var conn = new NpgsqlConnection(f.SuperConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT c.stable_key FROM aut.clause c JOIN aut.content_variant v ON v.id = c.variant_id WHERE v.version_id = $1 AND v.is_master ORDER BY c.\"order\"", conn);
        cmd.Parameters.Add(new NpgsqlParameter { Value = versionId });
        var keys = new List<string>();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) keys.Add(r.GetString(0));
        return keys;
    }

    [Fact]
    public async Task Two_concurrent_publishes_of_one_version_let_exactly_one_through()
    {
        var (_, v, code) = await NewDocumentAsync("Concurrent Publish Policy");
        await Json(await ChangeInfoAsync(Author, v, "major", "First issue."));
        var s = await InScopeAsync(sp => sp.GetRequiredService<IVersionLifecycle>().SubmitAsync(v, default));
        await InScopeAsync(sp => sp.GetRequiredService<IVersionLifecycle>().ApproveAsync(v, Guid.NewGuid(), s.ContentHash!, default));

        async Task<string> Publish()
        {
            try
            {
                await InScopeAsync(sp => sp.GetRequiredService<IVersionLifecycle>().MarkPublishedAsync(v, new DateOnly(2026, 12, 6), default));
                return "ok";
            }
            catch (EpmsProblemException e) { return e.Code; }
        }
        var results = await Task.WhenAll(Publish(), Publish());
        Assert.Equal(["invalid_version_transition", "ok"], results.Order());
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE action = 'ver.version.published' AND object_id = '{code}'", f.TestB.Id, f.AppConnectionString));
    }

    [Fact]
    public async Task A_history_of_fifty_versions_lists_within_300_ms()
    {
        var (docId, first, code) = await NewDocumentAsync("Long History Policy");
        var me = await B(Author).GetFromJsonAsync<JsonElement>("/api/v1/me");
        var author = me.GetProperty("userId").GetGuid();
        await InScopeAsync<object?>(async sp =>
        {
            var commands = sp.GetRequiredService<IVersionCommands>();
            var seeding = sp.GetRequiredService<IVersionSeeding>();
            var at = new DateTimeOffset(2022, 1, 1, 9, 0, 0, TimeSpan.Zero);
            var id = first;
            for (var i = 1; i <= 50; i++)
            {
                if (i > 1) id = (await commands.CreateDraftAsync(docId, author, $"{i - 1}.0", null, default)).Id;
                await seeding.FreezeAsync(id, new SeedVersionSpec($"{i}.0", "major", "published", at.AddDays(i * 7), $"Issue {i}."), default);
            }
            return null;
        });

        var client = B(Author);
        var url = $"{Ver}/documents/{docId}/versions";
        Assert.Equal(50, (await Json(await client.GetAsync(url))).GetProperty("items").GetArrayLength()); // warm-up
        var times = new List<double>();
        for (var i = 0; i < 10; i++)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            (await client.GetAsync(url)).EnsureSuccessStatusCode();
            times.Add(sw.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        Assert.True(times[8] < 300, $"p90 {times[8]:F0} ms for {code}");
    }

    [Fact]
    public async Task Restore_needs_no_open_revision()
    {
        var all = await VersionsAsync("POL-IT-0012", Author);
        var r = await f.Client(user: Author).PostAsync($"{Ver}/versions/{Id(all["v3.0"])}/restore", null);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal("draft_exists", await Code(r));
        // An employee can't see v3.0 at all.
        Assert.Equal(HttpStatusCode.NotFound, (await f.Client(user: Employee).PostAsync($"{Ver}/versions/{Id(all["v3.0"])}/restore", null)).StatusCode);
    }

    [Fact]
    public async Task The_nightly_check_reports_content_that_drifted_behind_the_guards()
    {
        var (_, v, code) = await NewDocumentAsync("Hash Drift Policy");
        await Json(await ChangeInfoAsync(Author, v, "major", "First issue."));
        var s = await InScopeAsync(sp => sp.GetRequiredService<IVersionLifecycle>().SubmitAsync(v, default));
        await InScopeAsync(sp => sp.GetRequiredService<IVersionLifecycle>().ApproveAsync(v, Guid.NewGuid(), s.ContentHash!, default));
        Assert.DoesNotContain(v, (await InScopeAsync(sp => sp.GetRequiredService<HashVerifier>().VerifyAllAsync(default))).Mismatched);

        // Someone with database superuser rights edits the frozen content with the guard switched off.
        await f.ScalarAsync("ALTER TABLE aut.content_variant DISABLE TRIGGER content_variant_guard");
        try
        {
            await f.ScalarAsync($"UPDATE aut.content_variant SET content_json = jsonb_set(content_json, '{{tampered}}', 'true') WHERE version_id = '{v}'");
        }
        finally
        {
            await f.ScalarAsync("ALTER TABLE aut.content_variant ENABLE TRIGGER content_variant_guard");
        }
        var result = await InScopeAsync(sp => sp.GetRequiredService<HashVerifier>().VerifyAllAsync(default));
        Assert.Contains(v, result.Mismatched);
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE action = 'ver.hash_mismatch' AND object_id = '{code}' AND after->>'step' = 'nightly'", f.TestB.Id, f.AppConnectionString));
        // G-M05-3: the people who watch audit integrity are alerted (a notification, not only the log line), once per tampered version.
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM kernel.outbox_message WHERE payload::text LIKE '%version.hash_mismatch%' AND payload::text LIKE '%{code}%'", f.TestB.Id));
        // Publishing the tampered version is refused.
        Assert.Equal("hash_mismatch", (await RefusedAsync(() => InScopeAsync(sp => sp.GetRequiredService<IVersionLifecycle>().MarkPublishedAsync(v, new DateOnly(2026, 12, 6), default)))).Code);
    }

    [Fact]
    public async Task Published_content_comes_from_the_version_in_force_in_both_languages()
    {
        var id = await DocumentIdAsync("POL-IT-0012");
        var p = await Json(await f.Client(user: Employee).GetAsync($"{Ver}/documents/{id}/published-content"));
        Assert.Equal("3.1", p.GetProperty("versionLabel").GetString());
        var clauses = p.GetProperty("clauses").EnumerateArray().ToDictionary(c => c.GetProperty("stableKey").GetString()!);
        Assert.False(clauses.ContainsKey("c3-5")); // the AI clause is only in v4.0 (in review)
        Assert.Contains("2 hours", clauses["c3-6"].GetProperty("textEn").GetString(), StringComparison.Ordinal);
        Assert.Contains("ساعتين", clauses["c3-6"].GetProperty("textAr").GetString(), StringComparison.Ordinal);
        await using var scope = await f.TenantScope(f.Nour);
        var provider = scope.ServiceProvider.GetRequiredService<Epms.Modules.Lib.Contracts.IPublishedContentProvider>();
        Assert.IsType<VersionDiffService>(provider);
    }
}
