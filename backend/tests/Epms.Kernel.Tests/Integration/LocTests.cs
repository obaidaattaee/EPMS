using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Loc.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M06 integration: the seeded POL-IT-0012 translation state, precise master change flags (moves and whitespace never flag), adding and
/// removing master clauses, resolving flags, the BR-19 gate, the version lock, read-only reviewers, debounced sync with one event per
/// batch, a new version copying states, the publication rule and reader language. Mutations run in "test-b".
/// </summary>
[Collection("epms")]
public sealed class LocTests(EpmsFixture f)
{
    private const string Author = "u03", Employee = "u01", Compliance = "u06", Auditor = "u07";
    private const string Loc = "/api/v1/loc", Lab = "test-b";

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

    private HttpClient B(string user) => f.Client(tenant: Lab, user: user);

    private async Task<Guid> DocumentIdAsync(string code, string tenant = "nour") =>
        (await f.Client(tenant: tenant, user: Compliance).GetFromJsonAsync<JsonElement>($"/api/v1/lib/documents/{code}")).GetProperty("document").GetProperty("id").GetGuid();

    private async Task<Guid> VersionIdAsync(string code, string label)
    {
        var list = await Json(await f.Client(user: Author).GetAsync($"/api/v1/ver/documents/{await DocumentIdAsync(code)}/versions"));
        return list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("version"))
            .First(v => v.GetProperty("displayLabel").GetString() == label).GetProperty("id").GetGuid();
    }

    private static Dictionary<string, JsonElement> Rows(JsonElement grid) =>
        grid.GetProperty("rows").EnumerateArray().ToDictionary(r => r.GetProperty("stableKey").GetString()!, r => r);

    private static string State(JsonElement grid, string key) => Rows(grid)[key].GetProperty("state").GetString()!;

    private static List<string> Flagged(JsonElement grid) =>
        [.. grid.GetProperty("rows").EnumerateArray().Where(r => r.GetProperty("state").GetString() != "current").Select(r => r.GetProperty("stableKey").GetString()!).Order()];

    [Fact]
    public async Task The_seeded_v4_translation_flags_exactly_3_2_3_4_and_3_5_and_is_read_only_while_in_review()
    {
        var v4 = await VersionIdAsync("POL-IT-0012", "v4.0");
        var grid = await Json(await f.Client(user: Author).GetAsync($"{Loc}/versions/{v4}/translations/ar/grid"));
        Assert.Equal(["c3-2", "c3-4", "c3-5"], Flagged(grid));
        var rows = Rows(grid);
        Assert.Equal(("outdated", "modified"), (rows["c3-2"].GetProperty("state").GetString(), rows["c3-2"].GetProperty("masterChange").GetString()));
        Assert.Equal(("untranslated", "added"), (rows["c3-5"].GetProperty("state").GetString(), rows["c3-5"].GetProperty("masterChange").GetString()));
        // The mini redline: what changed in the English master since the Arabic was synced.
        var tokens = rows["c3-2"].GetProperty("masterDiffTokens").EnumerateArray().Where(t => t.GetProperty("op").GetString() != "eq")
            .Select(t => (t.GetProperty("op").GetString(), t.GetProperty("text").GetString())).ToList();
        Assert.Contains("remote access", string.Join(' ', tokens.Where(t => t.Item1 == "ins").Select(t => t.Item2)));
        Assert.Contains("wherever it is available", string.Join(' ', tokens.Where(t => t.Item1 == "del").Select(t => t.Item2)));
        Assert.Equal(("ltr", "en"), (rows["c3-2"].GetProperty("master").GetProperty("dir").GetString(), rows["c3-2"].GetProperty("master").GetProperty("lang").GetString()));
        Assert.Equal(("rtl", "ar"), (rows["c3-2"].GetProperty("translation").GetProperty("dir").GetString(), rows["c3-2"].GetProperty("translation").GetProperty("lang").GetString()));
        Assert.Equal("outdated", grid.GetProperty("status").GetString());
        Assert.True(grid.GetProperty("locked").GetBoolean());
        Assert.True(grid.GetProperty("readOnly").GetBoolean());
        Assert.Equal(3, grid.GetProperty("flagged").GetInt32());

        var only = await Json(await f.Client(user: Author).GetAsync($"{Loc}/versions/{v4}/translations/ar/grid?onlyFlagged=true"));
        Assert.Equal(3, only.GetProperty("rows").GetArrayLength());
        // Locked: every mutation answers 409 version_locked.
        var id = grid.GetProperty("translationId").GetGuid();
        Assert.Equal("version_locked", (await Problem(await f.Client(user: Author).PostAsync($"{Loc}/translations/{id}/clauses/c3-4/confirm", null), HttpStatusCode.Conflict)).GetProperty("code").GetString());
        Assert.Equal("version_locked", (await Problem(await f.Client(user: Author).PostAsJsonAsync($"{Loc}/versions/{v4}/translations", new { language = "ar" }), HttpStatusCode.Conflict)).GetProperty("code").GetString());

        // Approvers and auditors read it; an employee doesn't see the version at all.
        Assert.Equal(HttpStatusCode.OK, (await f.Client(user: Auditor).GetAsync($"{Loc}/versions/{v4}/translations/ar/grid")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await f.Client(user: Employee).GetAsync($"{Loc}/versions/{v4}/translations/ar/grid")).StatusCode);
        // On the published version an employee can see, the grid is still refused.
        var v31 = await VersionIdAsync("POL-IT-0012", "v3.1");
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Client(user: Employee).GetAsync($"{Loc}/versions/{v31}/translations/ar/grid")).StatusCode);
    }

    [Fact]
    public async Task Document_statuses_gate_and_reader_language_follow_the_seed()
    {
        await using (var scope = await f.TenantScope(f.Nour))
        {
            var status = scope.ServiceProvider.GetRequiredService<ITranslationStatus>();
            Assert.Equal("outdated", await status.ForDocumentAsync(await DocumentIdAsync("PRC-IS-0007"), default));
            Assert.Equal("missing", await status.ForDocumentAsync(await DocumentIdAsync("STD-IT-0011"), default));
            Assert.Equal("current", await status.ForDocumentAsync(await DocumentIdAsync("POL-HR-0003"), default));

            // POL requires every translation to be current; a standard publishes with a banner.
            var gate = scope.ServiceProvider.GetRequiredService<ILocalizationGate>();
            var pol = await gate.CanPublishAsync(await VersionIdAsync("POL-IT-0012", "v4.0"), default);
            Assert.False(pol.Allowed);
            Assert.Equal(["ar"], pol.BlockingLanguages);
            var prc = await gate.CanPublishAsync(await VersionIdAsync("PRC-IS-0007", "v1.4"), default);
            Assert.True(prc.Allowed);
            Assert.Equal(["ar"], prc.BannerLanguages);
        }

        // Sara prefers Arabic: current Arabic for POL-IT-0012 and banner B for PRC-IS-0007.
        var sara = f.Client(user: Employee);
        var aup = await Json(await sara.GetAsync($"{Loc}/documents/{await DocumentIdAsync("POL-IT-0012")}/reader-language"));
        Assert.Equal(("ar", false, false), (aup.GetProperty("lang").GetString(), aup.GetProperty("isFallback").GetBoolean(), aup.GetProperty("isOutdated").GetBoolean()));
        var prcReader = await Json(await sara.GetAsync($"{Loc}/documents/{await DocumentIdAsync("PRC-IS-0007")}/reader-language"));
        Assert.Equal(("ar", "translation_outdated"), (prcReader.GetProperty("lang").GetString(), prcReader.GetProperty("notice").GetString()));
        Assert.Equal(2, prcReader.GetProperty("outdatedKeys").GetArrayLength());
        var en = await Json(await sara.GetAsync($"{Loc}/documents/{await DocumentIdAsync("PRC-IS-0007")}/reader-language?lang=en"));
        Assert.Equal(("en", JsonValueKind.Null), (en.GetProperty("lang").GetString(), en.GetProperty("notice").ValueKind));
        // STD-IT-0011 (in review, so Sara can't open it) has no Arabic variant: a reviewer asking for Arabic gets the master with notice A.
        Assert.Equal(HttpStatusCode.NotFound, (await sara.GetAsync($"{Loc}/documents/{await DocumentIdAsync("STD-IT-0011")}/reader-language")).StatusCode);
        var std = await Json(await f.Client(user: Compliance).GetAsync($"{Loc}/documents/{await DocumentIdAsync("STD-IT-0011")}/reader-language?lang=ar"));
        Assert.Equal(("en", true, "master_only"), (std.GetProperty("lang").GetString(), std.GetProperty("isFallback").GetBoolean(), std.GetProperty("notice").GetString()));
        Assert.Equal(["en"], std.GetProperty("available").EnumerateArray().Select(x => x.GetString()));
    }

    // ── test-b lifecycle ─────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<(Guid DocumentId, Guid VersionId)> NewDocumentAsync(string title)
    {
        var t = f.TestB.Id;
        await f.ScalarAsync($"INSERT INTO adm.category (id, tenant_id, key, name_en, name_ar, created_at, updated_at) SELECT gen_random_uuid(), '{t}', 'ver-lab', 'Versions lab', 'مختبر الإصدارات', now(), now() WHERE NOT EXISTS (SELECT 1 FROM adm.category WHERE tenant_id = '{t}' AND key = 'ver-lab')");
        await f.ScalarAsync($"INSERT INTO adm.org_unit (id, tenant_id, code, name_en, name_ar, created_at, updated_at) SELECT gen_random_uuid(), '{t}', 'VLAB', 'Versions lab', 'مختبر الإصدارات', now(), now() WHERE NOT EXISTS (SELECT 1 FROM adm.org_unit WHERE tenant_id = '{t}' AND code = 'VLAB')");
        var catalog = await B(Author).GetFromJsonAsync<JsonElement>("/api/v1/lib/catalog");
        var category = catalog.GetProperty("categories").EnumerateArray().First(c => c.GetProperty("key").GetString() == "ver-lab").GetProperty("id").GetGuid();
        var created = await Json(await B(Author).PostAsJsonAsync("/api/v1/aut/drafts", new
        {
            typeCode = "POL", start = "template",
            meta = new { titleEn = title, titleAr = "سياسة اختبار الترجمة", categoryId = category, departmentCode = "VLAB", classification = "internal", masterLanguage = "en" },
        }));
        var docId = created.GetProperty("documentId").GetGuid();
        await f.ScalarAsync($"UPDATE lib.document SET languages = ARRAY['en','ar'] WHERE id = '{docId}'");
        return (docId, created.GetProperty("versionId").GetGuid());
    }

    private async Task<T> InLabAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = await f.TenantScope(f.TestB);
        return await work(scope.ServiceProvider);
    }

    private async Task<Guid> AuthorIdAsync() =>
        (await B(Author).GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetGuid();

    /// <summary>Writes master clauses directly (what the editor's collab save does), returning the clause keys in order.</summary>
    private async Task<List<string>> WriteMasterAsync(Guid versionId, Guid editor, Func<int, string> text)
    {
        var keys = await InLabAsync(async sp => (await sp.GetRequiredService<IContentStore>().GetClausesAsync(versionId, "en", default))
            .Where(c => !c.IsHeading).Select(c => c.StableKey).ToList());
        for (var i = 0; i < keys.Count; i++)
        {
            var k = keys[i];
            var s = text(i);
            await InLabAsync(sp => sp.GetRequiredService<IClauseEditor>().UpsertClauseAsync(versionId, "en", k, new JsonArray(new JsonObject { ["type"] = "text", ["text"] = s }), editor, default));
        }
        return keys;
    }

    private Task<VariantInfo> SetMasterAsync(Guid versionId, Guid editor, string key, string text) =>
        InLabAsync(sp => sp.GetRequiredService<IClauseEditor>().UpsertClauseAsync(versionId, "en", key, new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), editor, default));

    private Task<HttpResponseMessage> SetTextAsync(Guid translationId, string key, string text) =>
        B(Author).PutAsJsonAsync($"{Loc}/translations/{translationId}/clauses/{key}", new { text });

    private async Task<long> EventsAsync(string type, Guid versionId) =>
        await f.ScalarAsync($"SELECT count(*) FROM kernel.outbox_message WHERE type = '{type}' AND payload->>'versionId' = '{versionId}'");

    [Fact]
    public async Task A_rich_translation_keeps_bold_links_and_footnotes()
    {
        // G-M06-2: the grid cell editor saves inline content; marks and footnotes survive the save and come back in the grid.
        var (_, v) = await NewDocumentAsync("Rich Translation Policy");
        var keys = await WriteMasterAsync(v, await AuthorIdAsync(), i => $"Clause {i + 1} with a rule.");
        var grid = await Json(await B(Author).PostAsJsonAsync($"{Loc}/versions/{v}/translations", new { language = "ar" }));
        var id = grid.GetProperty("translationId").GetGuid();
        var content = JsonNode.Parse("""
            [{"type":"text","text":"يجب ","marks":[{"type":"bold"}]},
             {"type":"text","text":"الالتزام","marks":[{"type":"link","attrs":{"href":"https://intranet.example/policy"}}]},
             {"type":"footnote","attrs":{"text":"انظر الملحق"}}]
            """);
        var saved = await Json(await B(Author).PutAsJsonAsync($"{Loc}/translations/{id}/clauses/{keys[0]}", new { content }));
        var cell = Rows(saved)[keys[0]].GetProperty("translation");
        var inline = cell.GetProperty("inline").EnumerateArray().ToList();
        Assert.Equal("bold", inline[0].GetProperty("marks")[0].GetProperty("type").GetString());
        Assert.Equal("https://intranet.example/policy", inline[1].GetProperty("marks")[0].GetProperty("attrs").GetProperty("href").GetString());
        Assert.Equal("انظر الملحق", inline[2].GetProperty("attrs").GetProperty("text").GetString());
        Assert.Contains("<strong>", cell.GetProperty("html").GetString());
        Assert.Contains("<a href=\"https://intranet.example/policy\">", cell.GetProperty("html").GetString());
        // A reload of the grid returns the same rich content.
        var again = Rows(await Json(await B(Author).GetAsync($"{Loc}/versions/{v}/translations/ar/grid")))[keys[0]].GetProperty("translation");
        Assert.Equal(3, again.GetProperty("inline").GetArrayLength());
        // Nodes outside the inline model are refused.
        await Problem(await B(Author).PutAsJsonAsync($"{Loc}/translations/{id}/clauses/{keys[0]}",
            new { content = JsonNode.Parse("""[{"type":"image","attrs":{"src":"x"}}]""") }), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_translation_starts_from_the_skeleton_flags_only_changed_clauses_and_cannot_be_current_with_flags()
    {
        var (docId, v) = await NewDocumentAsync("Translation Flow Policy");
        var me = await AuthorIdAsync();
        var keys = await WriteMasterAsync(v, me, i => $"Clause number {i + 1} sets a rule for everyone.");
        Assert.True(keys.Count >= 4);

        // Start: the master language is refused, Arabic gets every clause untranslated.
        Assert.Equal("master_language", (await Problem(await B(Author).PostAsJsonAsync($"{Loc}/versions/{v}/translations", new { language = "en" }), HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString());
        var grid = await Json(await B(Author).PostAsJsonAsync($"{Loc}/versions/{v}/translations", new { language = "ar" }));
        var id = grid.GetProperty("translationId").GetGuid();
        Assert.Equal("in_progress", grid.GetProperty("status").GetString());
        Assert.All(keys, k => Assert.Equal("untranslated", State(grid, k)));
        Assert.Equal(1, await EventsAsync("Loc.TranslationStarted", v));
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE action = 'loc.translation.started'", f.TestB.Id, f.AppConnectionString) > 0 ? 1 : 0);
        Assert.Equal("in_progress", await f.ScalarAsync($"SELECT 1 FROM lib.document WHERE id = '{docId}' AND translation_status = 'in_progress'") == 1 ? "in_progress" : "?");
        Assert.Equal("translation_exists", (await Problem(await B(Author).PostAsJsonAsync($"{Loc}/versions/{v}/translations", new { language = "ar" }), HttpStatusCode.Conflict)).GetProperty("code").GetString());

        // BR-19: flags outstanding are listed.
        var blocked = await Problem(await B(Author).PostAsync($"{Loc}/translations/{id}/mark-current", null), HttpStatusCode.Conflict);
        Assert.Equal("flags_outstanding", blocked.GetProperty("code").GetString());
        Assert.Equal("untranslated", blocked.GetProperty("errors").GetProperty(keys[0])[0].GetString());

        // Mark updated needs a translation; confirm doesn't apply to an untranslated clause.
        Assert.Equal("no_change_since_flag", (await Problem(await B(Author).PostAsync($"{Loc}/translations/{id}/clauses/{keys[0]}/mark-updated", null), HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString());
        Assert.Equal("clause_untranslated", (await Problem(await B(Author).PostAsync($"{Loc}/translations/{id}/clauses/{keys[0]}/confirm", null), HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString());

        // Headings and clauses get their Arabic, then each is marked updated.
        foreach (var k in Rows(grid).Where(r => r.Value.GetProperty("state").GetString() == "untranslated").Select(r => r.Key))
        {
            var edited = await Json(await SetTextAsync(id, k, $"ترجمة {k}"));
            Assert.True(Rows(edited)[k].GetProperty("editedSinceFlag").GetBoolean());
            await Json(await B(Author).PostAsync($"{Loc}/translations/{id}/clauses/{k}/mark-updated", null));
        }
        var current = await Json(await B(Author).PostAsync($"{Loc}/translations/{id}/mark-current", null));
        Assert.Equal("current", current.GetProperty("status").GetString());
        Assert.Equal(100, current.GetProperty("pct").GetInt32());
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM lib.document WHERE id = '{docId}' AND translation_status = 'current'"));
        Assert.True(await f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE action = 'loc.translation.marked_current'", f.TestB.Id, f.AppConnectionString) > 0);
        Assert.True(await f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE action = 'loc.clause.updated'", f.TestB.Id, f.AppConnectionString) >= keys.Count);

        // Master edits: a moved... (keys don't change), a double space and a real change. Only the real change flags.
        await SetMasterAsync(v, me, keys[1], "Clause number 2  sets a rule   for everyone.");
        await SetMasterAsync(v, me, keys[2], "Clause number 3 sets a stricter rule for everyone.");
        var afterEdit = await Json(await B(Author).GetAsync($"{Loc}/versions/{v}/translations/ar/grid"));
        Assert.Equal([keys[2]], Flagged(afterEdit));
        Assert.Equal("outdated", afterEdit.GetProperty("status").GetString());
        Assert.Equal(1, await EventsAsync("Loc.ClausesFlagged", v) - 1); // one batch for the start, one for this edit
        var ins = Rows(afterEdit)[keys[2]].GetProperty("masterDiffTokens").EnumerateArray().Where(t => t.GetProperty("op").GetString() == "ins").Select(t => t.GetProperty("text").GetString());
        Assert.Contains("stricter", string.Join(' ', ins));

        // Confirm unchanged (no edit needed); mark updated without an edit is refused.
        Assert.Equal("no_change_since_flag", (await Problem(await B(Author).PostAsync($"{Loc}/translations/{id}/clauses/{keys[2]}/mark-updated", null), HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString());
        var confirmed = await Json(await B(Author).PostAsync($"{Loc}/translations/{id}/clauses/{keys[2]}/confirm", null));
        Assert.Equal("confirmed", Rows(confirmed)[keys[2]].GetProperty("resolution").GetString());
        Assert.Equal("in_progress", confirmed.GetProperty("status").GetString()); // "current" needs the explicit mark again

        // A removed master clause: Remove from translation deletes the Arabic clause too.
        await InLabAsync(sp => sp.GetRequiredService<IClauseEditor>().RemoveClauseAsync(v, "en", keys[3], me, default));
        var removed = await Json(await B(Author).GetAsync($"{Loc}/versions/{v}/translations/ar/grid"));
        Assert.Equal("removed", Rows(removed)[keys[3]].GetProperty("masterChange").GetString());
        await Json(await B(Author).PostAsync($"{Loc}/translations/{id}/clauses/{keys[3]}/remove", null));
        var arKeys = await InLabAsync(async sp => (await sp.GetRequiredService<IContentStore>().GetClausesAsync(v, "ar", default)).Select(c => c.StableKey).ToList());
        Assert.DoesNotContain(keys[3], arKeys);

        // ETag: a stale If-Match is refused.
        var stale = new HttpRequestMessage(HttpMethod.Post, $"{Loc}/translations/{id}/mark-current");
        stale.Headers.TryAddWithoutValidation("If-Match", "\"v1\"");
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await B(Author).SendAsync(stale)).StatusCode);
        Assert.Equal("current", (await Json(await B(Author).PostAsync($"{Loc}/translations/{id}/mark-current", null))).GetProperty("status").GetString());

        // Reviewers read, never write.
        Assert.Equal(HttpStatusCode.OK, (await B(Auditor).GetAsync($"{Loc}/versions/{v}/translations/ar/grid")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await B(Auditor).PostAsync($"{Loc}/translations/{id}/clauses/{keys[0]}/confirm", null)).StatusCode);

        // In review: locked.
        await InLabAsync(async sp =>
        {
            await sp.GetRequiredService<IVersionCommands>().SetChangeInfoAsync(v, new ChangeInfo("major", "First issue.", null, null, null, null, false), default);
            return await sp.GetRequiredService<IVersionLifecycle>().SubmitAsync(v, default);
        });
        Assert.Equal(HttpStatusCode.Conflict, (await SetTextAsync(id, keys[0], "x")).StatusCode);
        var locked = await Json(await B(Author).GetAsync($"{Loc}/versions/{v}/translations/ar/grid"));
        Assert.True(locked.GetProperty("locked").GetBoolean());
    }

    [Fact]
    public async Task Rapid_master_saves_sync_once_and_a_new_version_copies_the_translation_state()
    {
        var (docId, v) = await NewDocumentAsync("Translation Debounce Policy");
        var me = await AuthorIdAsync();
        var keys = await WriteMasterAsync(v, me, i => $"Rule {i + 1} applies to all staff.");
        var grid = await Json(await B(Author).PostAsJsonAsync($"{Loc}/versions/{v}/translations", new { language = "ar" }));
        var id = grid.GetProperty("translationId").GetGuid();
        foreach (var k in Rows(grid).Where(r => r.Value.GetProperty("state").GetString() == "untranslated").Select(r => r.Key))
        {
            await Json(await SetTextAsync(id, k, $"قاعدة {k}"));
            await Json(await B(Author).PostAsync($"{Loc}/translations/{id}/clauses/{k}/mark-updated", null));
        }
        await Json(await B(Author).PostAsync($"{Loc}/translations/{id}/mark-current", null));
        var flaggedBefore = await EventsAsync("Loc.ClausesFlagged", v);

        // Five collab saves of the master in a burst: the handler schedules a debounced sync; the jobs run one effective sync.
        await SetMasterAsync(v, me, keys[0], "Rule 1 applies to all staff and contractors.");
        await InLabAsync(async sp =>
        {
            var handler = sp.GetRequiredService<Epms.Modules.Loc.Application.MasterChangeHandler>();
            for (var i = 0; i < 5; i++)
                await handler.HandleAsync(new ContentSaved(docId, v, Guid.Empty, "en", [me]), default);
            return 0;
        });
        await f.DrainJobsAsync();
        Assert.Equal(1, await EventsAsync("Loc.ClausesFlagged", v) - flaggedBefore);
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM loc.clause_sync WHERE translation_id = '{id}' AND state = 'outdated'"));
        // A translation save never flags anything.
        await InLabAsync(async sp =>
        {
            var handler = sp.GetRequiredService<Epms.Modules.Loc.Application.MasterChangeHandler>();
            await handler.HandleAsync(new ContentSaved(docId, v, Guid.Empty, "ar", [me]), default);
            return 0;
        });
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM loc.clause_sync WHERE translation_id = '{id}' AND state = 'outdated'"));

        // Publish, then a new version: the Arabic and its states come along (one clause still outdated).
        await Json(await B(Author).PostAsync($"{Loc}/translations/{id}/clauses/{keys[0]}/confirm", null));
        await Json(await B(Author).PostAsync($"{Loc}/translations/{id}/mark-current", null));
        await InLabAsync(async sp =>
        {
            var lifecycle = sp.GetRequiredService<IVersionLifecycle>();
            await sp.GetRequiredService<IVersionCommands>().SetChangeInfoAsync(v, new ChangeInfo("major", "First issue.", null, null, null, null, false), default);
            var s = await lifecycle.SubmitAsync(v, default);
            await lifecycle.ApproveAsync(v, Guid.NewGuid(), s.ContentHash!, default);
            return await lifecycle.MarkPublishedAsync(v, new DateOnly(2026, 12, 1), default);
        });
        var next = await Json(await B(Author).PostAsync($"/api/v1/aut/documents/{docId}/new-draft", null));
        var v2 = next.GetProperty("versionId").GetGuid();
        var copied = await Json(await B(Author).GetAsync($"{Loc}/versions/{v2}/translations/ar/grid"));
        Assert.Equal("current", copied.GetProperty("status").GetString());
        Assert.Empty(Flagged(copied));
        Assert.Equal("confirmed", Rows(copied)[keys[0]].GetProperty("resolution").GetString());
    }
}
