using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Epms.Modules.Authoring.Application;
using Epms.Modules.Authoring.Infrastructure;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M04 integration: the seeded v4.0 draft and who may read or edit it, the wizard (template, upload, clone) through M03 into a version and
/// a variant, the save guards, "New version" (keys kept, Under revision, draft_exists), the collaboration store hook (shared key,
/// idempotent), comments and mentions, attachments, DOCX upload → preview → search → convert, branded export through Gotenberg, templates.
/// </summary>
[Collection("epms")]
public sealed class AutTests(EpmsFixture f)
{
    private const string Author = "u03", CoAuthor = "u19", PolicyAdmin = "u05", Employee = "u01", Compliance = "u06", Auditor = "u07";
    private const string Aut = "/api/v1/aut";

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private static async Task<string> Code(HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

    private async Task<Guid> CategoryAsync(string key) =>
        (await f.Client(user: Author).GetFromJsonAsync<JsonElement>("/api/v1/lib/catalog")).GetProperty("categories").EnumerateArray()
            .First(c => c.GetProperty("key").GetString() == key).GetProperty("id").GetGuid();

    private async Task<JsonElement> CreateDraftAsync(string user, object body) =>
        await Json(await f.Client(user: user).PostAsJsonAsync($"{Aut}/drafts", body));

    private async Task<object> MetaAsync(string title) => new
    {
        titleEn = title, titleAr = "مسودة اختبار", categoryId = await CategoryAsync("sec"), departmentCode = "OPS", classification = "internal", masterLanguage = "en",
    };

    private async Task DeleteAsync(string user, Guid documentId) =>
        Assert.Equal(HttpStatusCode.NoContent, (await f.Client(user: user).DeleteAsync($"/api/v1/lib/documents/{documentId}")).StatusCode);

    [Fact]
    public async Task The_seeded_v4_in_review_is_read_only_for_its_authors_and_invisible_to_readers()
    {
        // M05 seed: v4.0 was submitted (in review), so the editor opens it read-only for everyone.
        var noura = await Json(await f.Client(user: Author).GetAsync($"{Aut}/editor/POL-IT-0012"));
        Assert.Equal("v4.0", noura.GetProperty("version").GetProperty("label").GetString());
        Assert.False(noura.GetProperty("canEdit").GetBoolean());
        Assert.Equal("in_review", noura.GetProperty("readOnlyReason").GetString());
        var clauses = noura.GetProperty("clauses").EnumerateArray().ToDictionary(c => c.GetProperty("stableKey").GetString()!, c => c);
        Assert.Equal("3.5", clauses["c3-5"].GetProperty("number").GetString());
        Assert.True(clauses["c3-5"].GetProperty("aiSuggested").GetBoolean());
        Assert.Equal("3.6", clauses["c3-6"].GetProperty("number").GetString()); // stable key c3-6 now numbered 3.6
        Assert.Contains(noura.GetProperty("submitChecks").EnumerateArray(), c => c.GetProperty("key").GetString() == "ai_resolved" && !c.GetProperty("ok").GetBoolean());

        var saad = await Json(await f.Client(user: CoAuthor).GetAsync($"{Aut}/editor/POL-IT-0012"));
        Assert.False(saad.GetProperty("canEdit").GetBoolean()); // the co-author reads it too (D-M04-2), but it's locked in review

        // An employee can read the published v3.1 but never the revision in progress.
        Assert.Equal(HttpStatusCode.NotFound, (await f.Client(user: Employee).GetAsync($"{Aut}/editor/POL-IT-0012")).StatusCode);
        var variantId = noura.GetProperty("variant").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await f.Client(user: Employee).GetAsync($"{Aut}/variants/{variantId}/threads")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await f.Client(user: Employee).PostAsync($"{Aut}/variants/{variantId}/collab-token", null)).StatusCode);

        // Compliance can view drafts (doc.view_drafts all); even doc.edit "all" can't change a version in review.
        Assert.False((await Json(await f.Client(user: Compliance).GetAsync($"{Aut}/editor/POL-IT-0012"))).GetProperty("canEdit").GetBoolean());

        var threads = await Json(await f.Client(user: Author).GetAsync($"{Aut}/variants/{variantId}/threads"));
        Assert.Equal(2, threads.GetArrayLength());
        Assert.Equal(["3.5", "3.6"], threads.EnumerateArray().Select(t => t.GetProperty("clauseNumber").GetString()).ToList());
        var attachments = await Json(await f.Client(user: Author).GetAsync($"{Aut}/versions/{noura.GetProperty("version").GetProperty("id").GetGuid()}/attachments"));
        Assert.Equal(2, attachments.GetArrayLength());
        Assert.All(attachments.EnumerateArray(), a => Assert.Equal("clean", a.GetProperty("status").GetString()));
    }

    [Fact]
    public async Task The_wizard_creates_document_version_and_variant_from_the_template_and_guards_saves()
    {
        var created = await CreateDraftAsync(Author, new { typeCode = "POL", start = "template", meta = await MetaAsync("Wizard Template Policy") });
        var code = created.GetProperty("code").GetString()!;
        var documentId = created.GetProperty("documentId").GetGuid();
        var versionId = created.GetProperty("versionId").GetGuid();
        try
        {
            Assert.StartsWith("POL-", code, StringComparison.Ordinal); // OPS keeps the demo's next POL-IT number untouched
            var c = f.Client(user: Author);
            var editor = await c.GetAsync($"{Aut}/editor/{code}");
            var view = await Json(editor);
            Assert.Equal("v0.1 draft", view.GetProperty("version").GetProperty("label").GetString());
            var sections = view.GetProperty("variant").GetProperty("content").GetProperty("content").EnumerateArray().ToList();
            Assert.Equal(8, sections.Count); // the POL template's 8 sections
            Assert.Equal(7, sections.Count(s => s.GetProperty("attrs").GetProperty("mandatory").GetBoolean()));
            Assert.Equal("Explain in 2–3 sentences why this document exists.", sections[0].GetProperty("attrs").GetProperty("guidanceEn").GetString());
            Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE action = 'doc.create' AND object_id = '{code}'", f.Nour.Id, f.AppConnectionString));
            Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE action = 'lib.document.created' AND object_id = '{code}'", f.Nour.Id, f.AppConnectionString));

            var etag = editor.Headers.ETag!.Tag;
            var content = JsonNode.Parse(view.GetProperty("variant").GetProperty("content").GetRawText())!.AsObject();
            var url = $"{Aut}/versions/{versionId}/variants/en";

            // No If-Match → 428; a mandatory section removed → 422; duplicate keys → 422.
            Assert.Equal((HttpStatusCode)428, (await c.PutAsJsonAsync(url, new { content })).StatusCode);
            var withoutPurpose = (JsonObject)content.DeepClone();
            withoutPurpose["content"]!.AsArray().RemoveAt(0);
            var req = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(new { content = withoutPurpose }) };
            req.Headers.TryAddWithoutValidation("If-Match", etag);
            var r = await c.SendAsync(req);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode);
            Assert.Equal("mandatory_section_removed", await Code(r));
            var dup = (JsonObject)content.DeepClone();
            var firstClause = dup["content"]![0]!["content"]![1]!;
            dup["content"]![1]!["content"]![1]!["attrs"]!["stableKey"] = firstClause["attrs"]!["stableKey"]!.GetValue<string>();
            req = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(new { content = dup }) };
            req.Headers.TryAddWithoutValidation("If-Match", etag);
            r = await c.SendAsync(req);
            Assert.Equal("duplicate_clause_key", await Code(r));

            // FS-M04-3 (security review): a locked section can't be unlocked, re-keyed, duplicated or have its heading edited.
            async Task<string> Refused(JsonObject body)
            {
                var put = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(new { content = body }) };
                put.Headers.TryAddWithoutValidation("If-Match", etag);
                var res = await c.SendAsync(put);
                Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
                return await Code(res);
            }
            var unlocked = (JsonObject)content.DeepClone();
            unlocked["content"]![0]!["attrs"]!.AsObject().Remove("mandatory");
            Assert.Equal("mandatory_section_changed", await Refused(unlocked));
            var twice = (JsonObject)content.DeepClone();
            var copy = twice["content"]![0]!.DeepClone().AsObject();
            copy["attrs"]!["stableKey"] = "s-copy";
            foreach (var child in copy["content"]!.AsArray()) if (child!["attrs"]?["stableKey"] is not null) child["attrs"]!["stableKey"] = "k-" + Guid.NewGuid().ToString("N");
            twice["content"]!.AsArray().Add(copy);
            Assert.Equal("duplicate_section_key", await Refused(twice));
            var heading = (JsonObject)content.DeepClone();
            heading["content"]![0]!["content"]![0]!["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "PurposeIt applies" });
            Assert.Equal("mandatory_heading_changed", await Refused(heading));

            // A valid save renumbers the projection and bumps the ETag; the stale ETag is then refused.
            firstClause["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "This policy protects remote work." });
            content["content"]![0]!["content"]![1]!["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "This policy protects remote work." });
            req = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(new { content }) };
            req.Headers.TryAddWithoutValidation("If-Match", etag);
            var epoch = view.GetProperty("variant").GetProperty("collabEpoch").GetInt32();
            var saved = await Json(await c.SendAsync(req));
            Assert.Equal(epoch + 1, saved.GetProperty("variant").GetProperty("collabEpoch").GetInt32()); // offline copies of the old history are discarded
            Assert.Equal("This policy protects remote work.", saved.GetProperty("clauses").EnumerateArray().First(x => x.GetProperty("number").GetString() == "1.1").GetProperty("textPlain").GetString());
            req = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(new { content }) };
            req.Headers.TryAddWithoutValidation("If-Match", etag);
            Assert.Equal(HttpStatusCode.PreconditionFailed, (await c.SendAsync(req)).StatusCode);
            Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE action = 'aut.content.first_edit' AND object_id = '{code}'", f.Nour.Id, f.AppConnectionString));

            // Another author can't edit it; options for later modules are refused.
            Assert.Equal(HttpStatusCode.NotFound, (await f.Client(user: "u12").GetAsync($"{Aut}/editor/{code}")).StatusCode);
            var ai = await f.Client(user: Author).PostAsJsonAsync($"{Aut}/drafts", new { typeCode = "POL", start = "ai", meta = await MetaAsync("x") });
            Assert.Equal("option_unavailable", await Code(ai));
        }
        finally { await DeleteAsync(Author, documentId); }
    }

    [Fact]
    public async Task New_version_keeps_stable_keys_moves_to_under_revision_and_opens_the_existing_draft()
    {
        var c = f.Client(user: PolicyAdmin);
        var doc = await c.GetFromJsonAsync<JsonElement>("/api/v1/lib/documents/POL-HR-0003");
        var id = doc.GetProperty("document").GetProperty("id").GetGuid();
        var created = await Json(await c.PostAsync($"{Aut}/documents/{id}/new-draft", null));
        var view = await Json(await c.GetAsync($"{Aut}/editor/POL-HR-0003"));
        Assert.Equal(created.GetProperty("versionId").GetGuid(), view.GetProperty("version").GetProperty("id").GetGuid());
        var published = await c.GetFromJsonAsync<JsonElement>("/api/v1/lib/documents/POL-HR-0003/content");
        var publishedKeys = published.GetProperty("clauses").EnumerateArray().Select(x => x.GetProperty("stableKey").GetString()).ToList();
        var draftKeys = view.GetProperty("clauses").EnumerateArray().Select(x => x.GetProperty("stableKey").GetString()).ToList();
        Assert.Equal(publishedKeys, draftKeys);
        Assert.Equal("under_revision", (await c.GetFromJsonAsync<JsonElement>("/api/v1/lib/documents/POL-HR-0003")).GetProperty("document").GetProperty("status").GetString());

        var again = await c.PostAsync($"{Aut}/documents/{id}/new-draft", null);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var problem = await again.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("draft_exists", problem.GetProperty("code").GetString());
        Assert.Equal("/documents/POL-HR-0003/edit", problem.GetProperty("detail").GetString());

        // Readers still get the published version (search and library), never the draft.
        Assert.Equal(HttpStatusCode.NotFound, (await f.Client(user: Employee).GetAsync($"{Aut}/editor/POL-HR-0003")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.Client(user: Employee).GetAsync("/api/v1/lib/documents/POL-HR-0003")).StatusCode);
        var mine = await f.Client(user: Employee).GetFromJsonAsync<JsonElement>("/api/v1/lib/documents?view=library&scope=mine&limit=100");
        Assert.Contains(mine.GetProperty("items").EnumerateArray(), i => i.GetProperty("code").GetString() == "POL-HR-0003"); // still applicable while under revision
        // An author who doesn't own it can't start one.
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Client(user: Author).PostAsync($"{Aut}/documents/{id}/new-draft", null)).StatusCode);
    }

    [Fact]
    public async Task Ai_suggestion_decisions_are_attributed_in_the_audit_and_need_edit_rights()
    {
        // PRC-OP-0008's seeded draft holds clause ai-1 flagged aiSuggested (BR-20); Compliance edits every document (doc.edit all).
        var c = f.Client(user: Compliance);
        var view = await c.GetFromJsonAsync<JsonElement>($"{Aut}/editor/PRC-OP-0008");
        var versionId = view.GetProperty("version").GetProperty("id").GetGuid();
        Assert.Contains(view.GetProperty("submitChecks").EnumerateArray(), x => x.GetProperty("key").GetString() == "ai_resolved" && !x.GetProperty("ok").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsJsonAsync($"{Aut}/versions/{versionId}/ai-decisions", new { stableKey = "ai-1", decision = "accepted" })).StatusCode);
        Assert.Equal(1, await f.ScalarAsync(
            "SELECT count(*) FROM kernel.audit_event WHERE action = 'aut.ai_suggestion.accepted' AND object_id = 'PRC-OP-0008' " +
            "AND after->>'clause' = 'ai-1' AND after->>'by' IS NOT NULL AND after->>'at' IS NOT NULL", f.Nour.Id, f.AppConnectionString));

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"{Aut}/versions/{versionId}/ai-decisions", new { stableKey = "ai-1", decision = "maybe" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsJsonAsync($"{Aut}/versions/{versionId}/ai-decisions", new { stableKey = "zzzzzzzzzz", decision = "rejected" })).StatusCode);
        // Someone who may read the draft but not edit it is refused; someone who can't see it doesn't learn it exists.
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Client(user: Auditor).PostAsJsonAsync($"{Aut}/versions/{versionId}/ai-decisions", new { stableKey = "ai-1", decision = "rejected" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await f.Client(user: Employee).PostAsJsonAsync($"{Aut}/versions/{versionId}/ai-decisions", new { stableKey = "ai-1", decision = "rejected" })).StatusCode);
        Assert.Equal(0, await f.ScalarAsync("SELECT count(*) FROM kernel.audit_event WHERE action = 'aut.ai_suggestion.rejected' AND object_id = 'PRC-OP-0008'", f.Nour.Id, f.AppConnectionString));
    }

    [Fact]
    public async Task The_collaboration_store_hook_needs_the_shared_key_and_is_idempotent()
    {
        var created = await CreateDraftAsync(Author, new { typeCode = "POL", start = "template", meta = await MetaAsync("Collab Hook Policy") });
        var documentId = created.GetProperty("documentId").GetGuid();
        try
        {
            var view = await Json(await f.Client(user: Author).GetAsync($"{Aut}/editor/{created.GetProperty("code").GetString()}"));
            var variantId = view.GetProperty("variant").GetProperty("id").GetGuid();
            var url = $"/api/v1/internal/aut/variants/{variantId}/state";
            var anon = f.Client(user: null);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(url)).StatusCode);
            var bad = f.Client(user: null);
            bad.DefaultRequestHeaders.Add("X-Internal-Key", "wrong");
            Assert.Equal(HttpStatusCode.Unauthorized, (await bad.GetAsync(url)).StatusCode);

            var hook = f.Client(user: null);
            hook.DefaultRequestHeaders.Add("X-Internal-Key", "test-internal-key");
            var loaded = await Json(await hook.GetAsync(url));
            Assert.True(loaded.GetProperty("editable").GetBoolean());
            var content = JsonNode.Parse(loaded.GetProperty("content").GetRawText())!.AsObject();
            content["content"]![0]!["content"]![1]!["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Typed together." });
            var me = (await f.Client(user: CoAuthor).GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetGuid();
            // The server's first load stores the state it built, without a projection; it never replaces a stored state.
            var initial = new { state = Convert.ToBase64String([9, 9]), content = loaded.GetProperty("content"), editors = Array.Empty<Guid>(), initial = true };
            Assert.False((await Json(await hook.PutAsJsonAsync(url, initial))).GetProperty("changed").GetBoolean());
            Assert.Equal("CQk=", (await Json(await hook.GetAsync(url))).GetProperty("state").GetString());
            Assert.Equal(0, await f.ScalarAsync($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Aut.ContentSaved' AND payload->>'variantId' = '{variantId}'", f.Nour.Id, f.AppConnectionString));
            var body = new { state = Convert.ToBase64String([1, 2, 3]), content, editors = new[] { me } };
            Assert.True((await Json(await hook.PutAsJsonAsync(url, body))).GetProperty("changed").GetBoolean());
            Assert.False((await Json(await hook.PutAsJsonAsync(url, body))).GetProperty("changed").GetBoolean()); // replay: no new projection
            Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Aut.ContentSaved' AND payload->>'variantId' = '{variantId}'", f.Nour.Id, f.AppConnectionString));
            var after = await Json(await f.Client(user: Author).GetAsync($"{Aut}/editor/{created.GetProperty("code").GetString()}"));
            Assert.Contains(me, after.GetProperty("version").GetProperty("editors").EnumerateArray().Select(e => e.GetGuid()));
            Assert.Equal("AQID", (await Json(await hook.GetAsync(url))).GetProperty("state").GetString());
            await Json(await hook.PutAsJsonAsync(url, initial));
            Assert.Equal("AQID", (await Json(await hook.GetAsync(url))).GetProperty("state").GetString());
            Assert.Equal($"nour:{variantId}", after.GetProperty("collabDocument").GetString());

            // Tokens only for editors.
            var token = await Json(await f.Client(user: Author).PostAsync($"{Aut}/variants/{variantId}/collab-token", null));
            Assert.Equal($"nour:{variantId}", token.GetProperty("documentName").GetString());
            // Another author (own scope, not the owner or a co-author) can neither see the draft nor get a token.
            Assert.Equal(HttpStatusCode.NotFound, (await f.Client(user: Employee, roles: "employee,author").PostAsync($"{Aut}/variants/{variantId}/collab-token", null)).StatusCode);
        }
        finally { await DeleteAsync(Author, documentId); }
    }

    [Fact]
    public async Task Image_links_go_to_the_uploader_and_to_people_who_can_see_a_draft_that_holds_the_image()
    {
        var created = await CreateDraftAsync(Author, new { typeCode = "POL", start = "template", meta = await MetaAsync("Image Policy") });
        var documentId = created.GetProperty("documentId").GetGuid();
        try
        {
            var a = f.Client(user: Author);
            byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0, 0x1F, 0x15, 0xC4, 0x89];
            var fileId = await FilePipelineTests.UploadAsync(f, a, "diagram.png", png, "image/png", "aut");
            var url = $"{Aut}/images/{fileId}/url";
            Assert.False(string.IsNullOrEmpty((await Json(await a.GetAsync(url))).GetProperty("url").GetString())); // the uploader, before it is placed
            Assert.Equal(HttpStatusCode.NotFound, (await f.Client(user: CoAuthor).GetAsync(url)).StatusCode); // not in any draft yet
            Assert.Equal(HttpStatusCode.NotFound, (await f.Client(user: CoAuthor).GetAsync($"/api/v1/kernel/files/{fileId}")).StatusCode);

            // Placed in a draft the co-author edits: the co-author may load it, a reader still may not.
            var hook = f.Client(user: null);
            hook.DefaultRequestHeaders.Add("X-Internal-Key", "test-internal-key");
            var variantId = (await Json(await a.GetAsync($"{Aut}/editor/{created.GetProperty("code").GetString()}"))).GetProperty("variant").GetProperty("id").GetGuid();
            var state = $"/api/v1/internal/aut/variants/{variantId}/state";
            var content = JsonNode.Parse((await Json(await hook.GetAsync(state))).GetProperty("content").GetRawText())!.AsObject();
            content["content"]![0]!["content"]!.AsArray().Add(new JsonObject { ["type"] = "image", ["attrs"] = new JsonObject { ["fileId"] = fileId.ToString(), ["src"] = "" } });
            await Json(await hook.PutAsJsonAsync(state, new { state = Convert.ToBase64String([4]), content, editors = Array.Empty<Guid>() }));
            var saad = (await f.Client(user: CoAuthor).GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetGuid();
            await Json(await a.PutAsJsonAsync($"{Aut}/versions/{created.GetProperty("versionId").GetGuid()}/coauthors", new { userIds = new[] { saad } }));
            Assert.False(string.IsNullOrEmpty((await Json(await f.Client(user: CoAuthor).GetAsync(url))).GetProperty("url").GetString()));
            Assert.Equal(HttpStatusCode.NotFound, (await f.Client(user: Employee).GetAsync(url)).StatusCode);
        }
        finally { await DeleteAsync(Author, documentId); }
    }

    [Fact]
    public async Task Each_changed_clause_records_who_changed_it_and_when()
    {
        // G-M05-2: saves stamp only the clauses whose content changed; unchanged clauses keep their earlier stamp.
        var created = await CreateDraftAsync(Author, new { typeCode = "POL", start = "template", meta = await MetaAsync("Clause Stamp Policy") });
        var documentId = created.GetProperty("documentId").GetGuid();
        var code = created.GetProperty("code").GetString()!;
        try
        {
            var a = f.Client(user: Author);
            var noura = (await f.Client(user: Author).GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetGuid();
            var saad = (await f.Client(user: CoAuthor).GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetGuid();
            var view = await Json(await a.GetAsync($"{Aut}/editor/{code}"));
            Assert.Empty(view.GetProperty("clauseChanges").EnumerateArray()); // a new draft: nothing changed yet
            var variantId = view.GetProperty("variant").GetProperty("id").GetGuid();
            var hook = f.Client(user: null);
            hook.DefaultRequestHeaders.Add("X-Internal-Key", "test-internal-key");
            var state = $"/api/v1/internal/aut/variants/{variantId}/state";
            var content = JsonNode.Parse((await Json(await hook.GetAsync(state))).GetProperty("content").GetRawText())!.AsObject();
            JsonObject Clause(string key, string text) => new()
            {
                ["type"] = "clause", ["attrs"] = new JsonObject { ["stableKey"] = key },
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
            };
            content["content"]![0]!["content"]!.AsArray().Add(Clause("cl-stamp-1", "First clause by Noura."));
            content["content"]![1]!["content"]!.AsArray().Add(Clause("cl-stamp-2", "Second clause by Noura."));
            await Json(await hook.PutAsJsonAsync(state, new { content, editors = new[] { noura } }));

            // Saad edits only the second clause.
            content["content"]![1]!["content"]!.AsArray().Last()!["content"]![0]!["text"] = "Second clause, reworded by Saad.";
            await Json(await hook.PutAsJsonAsync(state, new { content, editors = new[] { saad } }));

            var changes = (await Json(await a.GetAsync($"{Aut}/editor/{code}"))).GetProperty("clauseChanges").EnumerateArray()
                .ToDictionary(x => x.GetProperty("stableKey").GetString()!, x => x);
            Assert.Equal(2, changes.Count);
            Assert.Equal(noura, changes["cl-stamp-1"].GetProperty("changedBy").GetProperty("id").GetGuid());
            Assert.Equal(saad, changes["cl-stamp-2"].GetProperty("changedBy").GetProperty("id").GetGuid());
            Assert.True(changes["cl-stamp-2"].GetProperty("changedAt").GetDateTimeOffset() >= changes["cl-stamp-1"].GetProperty("changedAt").GetDateTimeOffset());
        }
        finally { await DeleteAsync(Author, documentId); }
    }

    [Fact]
    public async Task Comments_anchor_to_clauses_raise_mentions_and_follow_the_edit_rules()
    {
        var created = await CreateDraftAsync(Author, new { typeCode = "POL", start = "template", meta = await MetaAsync("Comment Policy") });
        var documentId = created.GetProperty("documentId").GetGuid();
        try
        {
            var a = f.Client(user: Author);
            var view = await Json(await a.GetAsync($"{Aut}/editor/{created.GetProperty("code").GetString()}"));
            var variantId = view.GetProperty("variant").GetProperty("id").GetGuid();
            var clauseKey = view.GetProperty("clauses").EnumerateArray().First(x => !x.GetProperty("isHeading").GetBoolean()).GetProperty("stableKey").GetString();
            var compliance = (await f.Client(user: Compliance).GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetGuid();
            var thread = await Json(await a.PostAsJsonAsync($"{Aut}/variants/{variantId}/threads", new { clauseKey, quote = "remote", body = $"@{{{compliance}}} please check" }));
            var threadId = thread.GetProperty("id").GetGuid();
            Assert.Equal("1.1", thread.GetProperty("clauseNumber").GetString());
            Assert.Equal(compliance, thread.GetProperty("comments")[0].GetProperty("mentions")[0].GetProperty("id").GetGuid());
            Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Aut.MentionRaised' AND payload->>'threadId' = '{threadId}'", f.Nour.Id, f.AppConnectionString));
            Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE action = 'aut.mention.raised' AND object_id = '{created.GetProperty("code").GetString()}'", f.Nour.Id, f.AppConnectionString));
            var unknown = await a.PostAsJsonAsync($"{Aut}/variants/{variantId}/threads", new { clauseKey = "nope", body = "x" });
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

            var reply = await Json(await f.Client(user: Compliance).PostAsJsonAsync($"{Aut}/threads/{threadId}/comments", new { body = "Looks fine." }));
            var first = reply.GetProperty("comments")[0];
            Assert.False(first.GetProperty("canDelete").GetBoolean()); // someone replied after it
            var firstId = first.GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.Conflict, (await a.DeleteAsync($"{Aut}/comments/{firstId}")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await a.PatchAsJsonAsync($"{Aut}/comments/{firstId}", new { body = "Edited within ten minutes" })).StatusCode);
            f.Clock.Offset = TimeSpan.FromMinutes(11);
            try { Assert.Equal(HttpStatusCode.Conflict, (await a.PatchAsJsonAsync($"{Aut}/comments/{firstId}", new { body = "Too late" })).StatusCode); }
            finally { f.Clock.Offset = TimeSpan.Zero; }

            var resolved = await Json(await a.PutAsJsonAsync($"{Aut}/threads/{threadId}/resolved", new { resolved = true }));
            Assert.Equal("resolved", resolved.GetProperty("status").GetString());
        }
        finally { await DeleteAsync(Author, documentId); }
    }

    [Fact]
    public async Task A_word_upload_is_sniffed_previewed_indexed_and_convertible()
    {
        var a = f.Client(user: Author);
        var phrase = $"zebracorn{Guid.NewGuid():N}"[..20];
        var model = new ExportModel("en", "docx", Watermarks.None, "Nour", "SRC", "Uploaded source", "", "draft", null, null, "", null, null, null,
            JsonNode.Parse($$"""{"type":"doc","content":[{"type":"section","attrs":{"key":"a","stableKey":"s1"},"content":[{"type":"heading","attrs":{"level":1},"content":[{"type":"text","text":"Rules"}]},{"type":"clause","attrs":{"stableKey":"c1"},"content":[{"type":"text","text":"The unique phrase is {{phrase}}."}]}]}]}""")!.AsObject(),
            new Dictionary<string, string>());
        var docx = DocxWriter.Write(model);
        const string Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

        // A renamed executable is refused before anything is created.
        var fake = await FilePipelineTests.UploadAsync(f, a, "fake.docx", [0x4D, 0x5A, 0x90, 0, 3, 0, 0, 0], Docx, "aut");
        var refused = await a.PostAsJsonAsync($"{Aut}/drafts", new { typeCode = "POL", start = "upload", sourceFileId = fake, meta = await MetaAsync("Fake") });
        Assert.Equal("file_type_mismatch", await Code(refused));

        var fileId = await FilePipelineTests.UploadAsync(f, a, "source.docx", docx, Docx, "aut");
        var created = await CreateDraftAsync(Author, new { typeCode = "POL", start = "upload", sourceFileId = fileId, meta = await MetaAsync("Uploaded Source Policy") });
        var documentId = created.GetProperty("documentId").GetGuid();
        var versionId = created.GetProperty("versionId").GetGuid();
        try
        {
            var view = await Json(await a.GetAsync($"{Aut}/editor/{created.GetProperty("code").GetString()}"));
            Assert.Equal("uploaded", view.GetProperty("variant").GetProperty("sourceMode").GetString());
            var preview = await Json(await a.GetAsync($"{Aut}/versions/{versionId}/variants/en/preview"));
            var previewUrl = preview.GetProperty("url").GetString()!;
            var pdf = await a.GetByteArrayAsync(previewUrl);
            Assert.Equal("%PDF"u8.ToArray(), pdf[..4]); // LibreOffice rendered it

            var hits = await Json(await a.GetAsync($"/api/v1/lib/search?q={phrase}"));
            Assert.Contains(hits.GetProperty("items").EnumerateArray(), h => h.GetProperty("code").GetString() == created.GetProperty("code").GetString());
            var reader = await Json(await f.Client(user: Employee).GetAsync($"/api/v1/lib/search?q={phrase}"));
            Assert.Equal(0, reader.GetProperty("total").GetInt32()); // drafts never reach readers

            var converted = await Json(await a.PostAsync($"{Aut}/versions/{versionId}/variants/en/convert", null));
            Assert.Contains(phrase, converted.GetProperty("html").GetString(), StringComparison.Ordinal);
            Assert.Equal("editor", (await Json(await a.GetAsync($"{Aut}/editor/{created.GetProperty("code").GetString()}"))).GetProperty("variant").GetProperty("sourceMode").GetString());
        }
        finally { await DeleteAsync(Author, documentId); }
    }

    [Fact]
    public async Task Exports_are_branded_watermarked_cached_and_respect_visibility()
    {
        var a = f.Client(user: Author);
        var view = await Json(await a.GetAsync($"{Aut}/editor/POL-IT-0012"));
        var documentId = view.GetProperty("document").GetProperty("id").GetGuid();
        var versionId = view.GetProperty("version").GetProperty("id").GetGuid();

        async Task<JsonElement> ExportAsync(HttpClient c, object body)
        {
            var job = await Json(await c.PostAsJsonAsync($"{Aut}/exports", body));
            await f.DrainJobsAsync();
            return await Json(await c.GetAsync($"{Aut}/exports/{job.GetProperty("id").GetGuid()}"));
        }

        var pdfJob = await ExportAsync(a, new { documentId, versionId, lang = "ar", format = "pdf" });
        Assert.Equal("done", pdfJob.GetProperty("status").GetString());
        var pdf = await a.GetByteArrayAsync(pdfJob.GetProperty("downloadUrl").GetString());
        Assert.Equal("%PDF"u8.ToArray(), pdf[..4]);
        using (var doc = UglyToad.PdfPig.PdfDocument.Open(pdf))
        {
            var text = string.Join(" ", doc.GetPages().Select(p => p.Text));
            Assert.Contains("POL-IT-0012", text, StringComparison.Ordinal);
        }

        var docxJob = await ExportAsync(a, new { documentId, versionId, lang = "en", format = "docx" });
        var docx = await a.GetByteArrayAsync(docxJob.GetProperty("downloadUrl").GetString());
        using (var ms = new MemoryStream(docx))
        using (var w = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(ms, false))
        {
            Assert.Contains("DRAFT", w.MainDocumentPart!.HeaderParts.Single().Header!.OuterXml, StringComparison.Ordinal);
            Assert.Contains("generative AI", w.MainDocumentPart.Document!.Body!.InnerText, StringComparison.Ordinal);
            Assert.DoesNotContain("browser extensions?", w.MainDocumentPart.Document.Body.InnerText, StringComparison.Ordinal); // comments never exported
        }

        // Same content again: served from the cache, no new job.
        var cached = await Json(await a.PostAsJsonAsync($"{Aut}/exports", new { documentId, versionId, lang = "en", format = "docx" }));
        Assert.Equal("done", cached.GetProperty("status").GetString());
        Assert.Equal(docxJob.GetProperty("fileId").GetGuid(), cached.GetProperty("fileId").GetGuid());

        // An employee may export the published version (Controlled copy) but not the draft.
        var forbidden = await f.Client(user: Employee).PostAsJsonAsync($"{Aut}/exports", new { documentId, versionId, lang = "en", format = "pdf" });
        Assert.Equal(HttpStatusCode.NotFound, forbidden.StatusCode);
        var publishedJob = await ExportAsync(f.Client(user: Employee), new { documentId, lang = "en", format = "pdf" });
        Assert.Equal("done", publishedJob.GetProperty("status").GetString());
        Assert.True(await f.ScalarAsync("SELECT count(*) FROM kernel.audit_event WHERE action = 'aut.export.requested'", f.Nour.Id, f.AppConnectionString) >= 4);
    }

    [Fact]
    public async Task Clones_get_new_keys_and_templates_version_on_save()
    {
        var a = f.Client(user: Author);
        var source = await a.GetFromJsonAsync<JsonElement>("/api/v1/lib/documents/POL-IT-0012");
        var clone = await CreateDraftAsync(Author, new { typeCode = "POL", start = "clone", cloneOfDocumentId = source.GetProperty("document").GetProperty("id").GetGuid(), copyAttachments = true, meta = await MetaAsync("Cloned Policy") });
        var documentId = clone.GetProperty("documentId").GetGuid();
        try
        {
            var view = await Json(await a.GetAsync($"{Aut}/editor/{clone.GetProperty("code").GetString()}"));
            var keys = view.GetProperty("clauses").EnumerateArray().Select(x => x.GetProperty("stableKey").GetString()!).ToList();
            Assert.DoesNotContain("c3-5", keys);
            Assert.All(keys, k => Assert.Equal(10, k.Length));
            Assert.Equal(15, keys.Count);
            var attachments = await Json(await a.GetAsync($"{Aut}/versions/{clone.GetProperty("versionId").GetGuid()}/attachments"));
            Assert.Equal(2, attachments.GetArrayLength());
        }
        finally { await DeleteAsync(Author, documentId); }

        // Templates: the policy admin saves a new version; an author may read the list but not change it.
        var admin = f.Client(user: PolicyAdmin);
        var types = await Json(await admin.GetAsync($"{Aut}/templates"));
        var gdl = types.EnumerateArray().First(t => t.GetProperty("typeCode").GetString() == "GDL");
        var templateId = gdl.GetProperty("templateId").GetGuid();
        var tpl = await Json(await admin.GetAsync($"{Aut}/templates/{templateId}"));
        var sections = tpl.GetProperty("sections").EnumerateArray().Select(s => new
        {
            key = s.GetProperty("key").GetString(), titleEn = s.GetProperty("titleEn").GetString(), titleAr = s.GetProperty("titleAr").GetString(),
            guidanceEn = s.GetProperty("guidanceEn").GetString(), guidanceAr = s.GetProperty("guidanceAr").GetString(), mandatory = s.GetProperty("mandatory").GetBoolean(),
        }).ToList();
        sections.Add(new { key = (string?)"examples", titleEn = (string?)"Examples", titleAr = (string?)"أمثلة", guidanceEn = (string?)null, guidanceAr = (string?)null, mandatory = false });
        var body = new { typeCode = "GDL", nameEn = "Guideline", nameAr = "إرشاد", sections };
        Assert.Equal(HttpStatusCode.Forbidden, (await a.PutAsJsonAsync($"{Aut}/templates/{templateId}", body)).StatusCode);
        var saved = await Json(await admin.PutAsJsonAsync($"{Aut}/templates/{templateId}", body));
        Assert.Equal(2, saved.GetProperty("version").GetInt32());
        Assert.Equal(5, saved.GetProperty("sections").GetArrayLength());
        var bad = await admin.PutAsJsonAsync($"{Aut}/templates/{saved.GetProperty("id").GetGuid()}", new { typeCode = "GDL", nameEn = "x", nameAr = "x", sections = new[] { new { key = "Bad Key", titleEn = "", titleAr = "x", mandatory = true } } });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }
}
