using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Epms.Kernel.Events;
using Epms.Modules.Lib.Application;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Lib.Domain;
using Epms.Modules.Lib.Infrastructure;
using Epms.Modules.Lib.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M03 integration: the seeded library, BR-11 restricted visibility (404, search, facets, related), audited confidential reads,
/// creation and delete rules, the visibility rule compiled to SQL and OpenSearch, the search golden set and the document importer.
/// </summary>
[Collection("epms")]
public sealed class LibTests(EpmsFixture f)
{
    private const string Employee = "u01", Compliance = "u06", PolicyAdmin = "u05", Author = "u03", Auditor = "u07", External = "u10";

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private static List<string> Codes(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("code").GetString()!).ToList();

    private static int Seeded(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Count(i => i.GetProperty("titleEn").GetString() is not { } t || !(t.StartsWith("Publishing ") || t.StartsWith("Test · ")));

    private Task<JsonElement> GetAsync(string user, string url) => f.Client(user: user).GetFromJsonAsync<JsonElement>(url);

    [Fact]
    public async Task Nour_library_is_seeded_and_scoped_per_persona()
    {
        var all = await GetAsync(PolicyAdmin, "/api/v1/lib/documents?view=documents&limit=100");
        // The 32 seeded documents, two of them archived long ago for the M13 retention demo (tests in the shared fixture create documents titled
        // "Publishing …" or "Test · …"; they are not part of the seed).
        Assert.Equal(32, Seeded(all));
        var library = await GetAsync(Employee, "/api/v1/lib/documents?view=library&scope=all&limit=100");
        // 21 published (POL-FN-0009 hidden) + POL-HR-0008 under revision (readers keep the published version, SRS §6.3) + retired Clean Desk
        Assert.Equal(23, Seeded(library));
        Assert.Contains("POL-IT-0004", Codes(library));
        var mine = await GetAsync(Employee, "/api/v1/lib/documents?view=library&scope=mine&limit=100");
        Assert.DoesNotContain("POL-IT-0004", Codes(mine)); // retired only under "All I can access" or the Retired filter
        Assert.All(mine.GetProperty("items").EnumerateArray(), i => Assert.Contains(i.GetProperty("status").GetString(), new[] { "published", "under_revision" }));
        Assert.Equal(0, (await GetAsync(External, "/api/v1/lib/documents?view=library&scope=all")).GetProperty("total").GetInt32());

        // Authors see their own documents and their department's (scope Own); the owner filter can't widen it.
        var author = Codes(await GetAsync(Author, "/api/v1/lib/documents?limit=100"));
        Assert.Contains("POL-IT-0015", author);
        Assert.DoesNotContain("STD-IT-0010", author); // IT, but someone else's in-review draft
        Assert.DoesNotContain("POL-HR-0003", author);
        var u12 = (await f.Client(user: "u12").GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetString();
        Assert.Empty(Codes(await GetAsync(Author, $"/api/v1/lib/documents?owner={u12}")));
    }

    [Fact]
    public async Task Without_document_permissions_the_list_is_forbidden()
    {
        // Only the Investigator bundle (no document keys): the nav item is hidden and the API refuses.
        var c = f.Client(user: "u08", roles: "investigator");
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync("/api/v1/lib/documents")).StatusCode);
    }

    [Fact]
    public async Task A_restricted_document_is_invisible_without_assignment_everywhere()
    {
        var c = f.Client(user: Compliance);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/v1/lib/documents/POL-FN-0009")).StatusCode);
        var search = await Json(await c.GetAsync("/api/v1/lib/search?q=Delegation%20of%20Authority"));
        Assert.Equal(0, search.GetProperty("total").GetInt32());
        var policies = await Json(await c.GetAsync("/api/v1/lib/search?q=policy"));
        // Facets never count it: every hit has exactly one category, so the category counts add up to the total.
        var facetTotal = policies.GetProperty("facets").GetProperty("category").EnumerateArray().Sum(b => b.GetProperty("count").GetInt32());
        Assert.Equal(policies.GetProperty("total").GetInt32(), facetTotal);
        Assert.DoesNotContain("POL-FN-0009", policies.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("code").GetString()));
        var suggest = await Json(await c.GetAsync("/api/v1/lib/search/suggest?q=POL-FN"));
        Assert.Equal(["POL-FN-0005"], suggest.EnumerateArray().Select(s => s.GetProperty("code").GetString()));
        var travel = await Json(await c.GetAsync("/api/v1/lib/documents/POL-FN-0005"));
        Assert.DoesNotContain("POL-FN-0009", travel.GetProperty("related").EnumerateArray().Select(r => r.GetProperty("document").GetProperty("code").GetString()));

        // Assigned users see it (Reem, Lina) and so does a member of the "Finance approvers" group (Khalid also owns it).
        foreach (var user in new[] { PolicyAdmin, Auditor, "u02" })
            Assert.Equal(HttpStatusCode.OK, (await f.Client(user: user).GetAsync("/api/v1/lib/documents/POL-FN-0009")).StatusCode);
        var assigned = await Json(await f.Client(user: PolicyAdmin).GetAsync("/api/v1/lib/search?q=Delegation%20of%20Authority"));
        Assert.Equal("POL-FN-0009", assigned.GetProperty("items")[0].GetProperty("code").GetString());
    }

    [Fact]
    public async Task Confidential_reads_are_audited_and_internal_reads_only_counted()
    {
        const string audited = "SELECT count(*) FROM kernel.audit_event WHERE action = 'doc.read' AND object_id = @c";
        long Count(string code) => f.ScalarAsync(audited.Replace("@c", $"'{code}'"), f.Nour.Id, f.AppConnectionString).GetAwaiter().GetResult();
        var before = Count("PRC-IS-0007");
        var d = await Json(await f.Client(user: Employee).GetAsync("/api/v1/lib/documents/PRC-IS-0007"));
        Assert.Equal("confidential", d.GetProperty("document").GetProperty("classification").GetString());
        Assert.Equal(before + 1, Count("PRC-IS-0007"));
        var internalBefore = Count("POL-IT-0012");
        var aup = await Json(await f.Client(user: Employee).GetAsync("/api/v1/lib/documents/POL-IT-0012"));
        Assert.Equal(internalBefore, Count("POL-IT-0012"));
        Assert.True(aup.GetProperty("views").GetInt64() > 0);
        var recent = await Json(await f.Client(user: Employee).GetAsync("/api/v1/lib/me/recent"));
        Assert.Equal("POL-IT-0012", recent[0].GetProperty("document").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Create_allocates_a_code_and_only_never_approved_drafts_can_be_deleted()
    {
        var admin = f.Client(user: PolicyAdmin);
        var catalog = await Json(await admin.GetAsync("/api/v1/lib/catalog"));
        var ops = catalog.GetProperty("categories").EnumerateArray().First(c => c.GetProperty("key").GetString() == "ops").GetProperty("id").GetString();
        var res = await admin.PostAsJsonAsync("/api/v1/lib/documents", new { typeCode = "GDL", titleEn = "Test guideline", categoryId = ops, departmentCode = "OPS" });
        var created = await Json(res);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        Assert.Matches("^GDL-OPS-\\d{4}$", created.GetProperty("code").GetString()!);
        var id = created.GetProperty("id").GetString();

        // Restricted needs an assignment; invalid metadata is a field error.
        var restricted = await admin.PostAsJsonAsync("/api/v1/lib/documents", new { typeCode = "GDL", titleEn = "Secret", categoryId = ops, departmentCode = "OPS", classification = "restricted" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, restricted.StatusCode);
        var bad = await admin.PostAsJsonAsync("/api/v1/lib/documents", new { typeCode = "NOPE", titleEn = "x", categoryId = ops, departmentCode = "OPS" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        // PATCH needs If-Match (428) and the current version (412).
        Assert.Equal((HttpStatusCode)428, (await admin.PatchAsJsonAsync($"/api/v1/lib/documents/{id}", new { titleEn = "Renamed" })).StatusCode);
        var stale = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/lib/documents/{id}") { Content = JsonContent.Create(new { titleEn = "Renamed" }) };
        stale.Headers.TryAddWithoutValidation("If-Match", "\"v9\"");
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await admin.SendAsync(stale)).StatusCode);
        var ok = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/lib/documents/{id}") { Content = JsonContent.Create(new { titleEn = "Renamed" }) };
        ok.Headers.TryAddWithoutValidation("If-Match", "\"v1\"");
        var patched = await Json(await admin.SendAsync(ok));
        Assert.Equal("Renamed", patched.GetProperty("document").GetProperty("titleEn").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/lib/documents/{id}")).StatusCode);
        var approved = await Json(await admin.GetAsync("/api/v1/lib/documents/PRC-IT-0014"));
        Assert.False(approved.GetProperty("document").GetProperty("canDelete").GetBoolean());
        var del = await admin.DeleteAsync($"/api/v1/lib/documents/{approved.GetProperty("document").GetProperty("id").GetString()}");
        Assert.Equal(HttpStatusCode.Conflict, del.StatusCode);
        Assert.Contains("cannot_delete_approved", await del.Content.ReadAsStringAsync());

        // Auditors read but never write.
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Client(user: Auditor).PostAsJsonAsync("/api/v1/lib/documents",
            new { typeCode = "GDL", titleEn = "x", categoryId = ops, departmentCode = "OPS" })).StatusCode);
    }

    [Fact]
    public async Task Relations_validate_and_show_inverse_labels()
    {
        var admin = f.Client(user: PolicyAdmin);
        var self = await admin.PostAsJsonAsync("/api/v1/lib/documents/POL-HR-0003/relations", new { target = "POL-HR-0003", kind = "references" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, self.StatusCode);
        var dup = await admin.PostAsJsonAsync("/api/v1/lib/documents/POL-IT-0012/relations", new { target = "POL-IS-0001", kind = "implements" });
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);
        // Retired documents are read-only; a supersedes loop is refused.
        var retired = await admin.PostAsJsonAsync("/api/v1/lib/documents/POL-IT-0004/relations", new { target = "POL-IT-0012", kind = "supersedes" });
        Assert.Equal(HttpStatusCode.Forbidden, retired.StatusCode);
        var first = await Json(await admin.PostAsJsonAsync("/api/v1/lib/documents/POL-HR-0003/relations", new { target = "POL-HR-0010", kind = "supersedes" }));
        var cycle = await admin.PostAsJsonAsync("/api/v1/lib/documents/POL-HR-0010/relations", new { target = "POL-HR-0003", kind = "supersedes" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, cycle.StatusCode);
        Assert.Contains("supersedes_cycle", await cycle.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/lib/relations/{first.GetProperty("relationId").GetString()}")).StatusCode);
        var added = await Json(await admin.PostAsJsonAsync("/api/v1/lib/documents/POL-HR-0003/relations", new { target = "POL-HR-0010", kind = "references" }));
        var other = await Json(await admin.GetAsync("/api/v1/lib/documents/POL-HR-0010"));
        Assert.Contains(other.GetProperty("related").EnumerateArray(), r => r.GetProperty("label").GetString() == "referenced_by"
            && r.GetProperty("document").GetProperty("code").GetString() == "POL-HR-0003");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/lib/relations/{added.GetProperty("relationId").GetString()}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Client(user: Employee)
            .PostAsJsonAsync("/api/v1/lib/documents/POL-HR-0003/relations", new { target = "POL-HR-0010", kind = "references" })).StatusCode);
    }

    [Fact]
    public async Task Search_golden_set()
    {
        var c = f.Client(user: Employee);
        async Task<JsonElement> S(string q) => await Json(await c.GetAsync($"/api/v1/lib/search?q={Uri.EscapeDataString(q)}"));

        // Clause hit → clause number for the deep link, highlighted with <mark>.
        var mfa = await S("multi-factor authentication");
        var top = mfa.GetProperty("items")[0];
        Assert.Equal("POL-IT-0012", top.GetProperty("code").GetString());
        Assert.Equal("3.2", top.GetProperty("clause").GetProperty("number").GetString());
        Assert.Contains("<mark>", top.GetProperty("snippetHtml").GetString());
        Assert.Equal(1.0, top.GetProperty("relevance").GetDouble());

        // Arabic normalization: ta marbuta / ha and alef variants meet.
        Assert.Equal(Codes(await S("سياسة الاستخدام")), Codes(await S("سياسه الاستخدام")));
        var amn = Codes(await S("أمن المعلومات"));
        Assert.Contains("POL-IS-0001", amn);
        Assert.Equal(amn, Codes(await S("امن المعلومات")));
        // Highlights come from the original text, not the normalized one.
        Assert.Contains("سياسة", (await S("سياسه الاستخدام")).GetProperty("items")[0].GetProperty("titleHtml").GetString());

        // English stemming, attachment text, ID prefix and facets.
        Assert.Contains("POL-IT-0012", Codes(await S("working remotely")));
        Assert.Contains("POL-HR-0008", Codes(await S("remote work"))); // under revision: readers keep finding the published version (SRS §6.3)
        var perDiem = (await S("per diem")).GetProperty("items")[0];
        Assert.Equal("POL-FN-0005", perDiem.GetProperty("code").GetString());
        Assert.Equal("Per diem rates 2026.pdf", perDiem.GetProperty("attachmentName").GetString());
        Assert.Equal("POL-IT-0012", Codes(await S("POL-IT-0012"))[0]);
        var facets = (await Json(await c.GetAsync("/api/v1/lib/search?q=policy&type=STD"))).GetProperty("facets");
        Assert.Contains(facets.GetProperty("type").EnumerateArray(), b => b.GetProperty("key").GetString() == "POL"); // own facet not narrowed
        var narrowed = await Json(await c.GetAsync("/api/v1/lib/search?q=policy&type=STD"));
        Assert.All(narrowed.GetProperty("items").EnumerateArray(), i => Assert.Equal("STD", i.GetProperty("typeCode").GetString()));
        Assert.Empty((await S("zzqxv nonsense")).GetProperty("items").EnumerateArray());
    }

    /// <summary>
    /// M03 §12 relevance gate: 40 queries (20 English, 20 Arabic with diacritics, alef / ya / ta-marbuta variants, stems and IDs),
    /// each with the document expected in the top 3. Fails below 90% recall@3.
    /// </summary>
    private static readonly (string Query, string Expected)[] Golden =
    [
        ("acceptable use", "POL-IT-0012"), ("code of conduct", "POL-HR-0003"), ("information security", "POL-IS-0001"),
        ("passwords", "STD-IS-0004"), ("authentication standard", "STD-IS-0004"), ("incident response", "PRC-IS-0007"),
        ("personal data protection", "POL-PR-0002"), ("travel expenses", "POL-FN-0005"), ("bribery", "POL-LG-0004"),
        ("corruption", "POL-LG-0004"), ("procurement approval", "PRC-FN-0011"), ("secure coding", "GDL-IS-0003"),
        ("health and safety", "POL-HS-0001"), ("conflict of interest", "POL-LG-0006"), ("data classification", "STD-PR-0002"),
        ("onboarding new employees", "PRC-HR-0012"), ("expense claim form", "FRM-FN-0002"), ("business continuity", "POL-OP-0003"),
        ("whistleblowing", "POL-HR-0010"), ("STD-IS-0002", "STD-IS-0002"),

        ("سياسة الاستخدام المقبول", "POL-IT-0012"), ("سياسه الاستخدام", "POL-IT-0012"), ("مدونة قواعد السلوك", "POL-HR-0003"),
        ("امن المعلومات", "POL-IS-0001"), ("أمن المعلومات", "POL-IS-0001"), ("كلمات المرور", "STD-IS-0004"), ("المصادقة", "STD-IS-0004"),
        ("الاستجابة للحوادث", "PRC-IS-0007"), ("حماية البيانات الشخصية", "POL-PR-0002"), ("السفر والمصروفات", "POL-FN-0005"),
        ("الرشوة", "POL-LG-0004"), ("مكافحة الفساد", "POL-LG-0004"), ("اعتماد المشتريات", "PRC-FN-0011"), ("البرمجة الامنة", "GDL-IS-0003"),
        ("الصحة والسلامة", "POL-HS-0001"), ("تعارض المصالح", "POL-LG-0006"), ("تصنيف البيانات", "STD-PR-0002"), ("التشفير", "STD-IS-0002"),
        ("استمراريه الاعمال", "POL-OP-0003"), ("سِيَاسَةُ الإِبْلَاغِ عَنِ المُخَالَفَات", "POL-HR-0010"),
    ];

    [Fact]
    public async Task Search_golden_set_recall_at_3_is_at_least_90_percent()
    {
        var c = f.Client(user: Employee);
        var misses = new List<string>();
        foreach (var (q, expected) in Golden)
        {
            var top = Codes(await Json(await c.GetAsync($"/api/v1/lib/search?q={Uri.EscapeDataString(q)}&limit=3"))).Take(3).ToList();
            if (!top.Contains(expected)) misses.Add($"{q} → [{string.Join(", ", top)}] (want {expected})");
        }
        Assert.Equal(40, Golden.Length);
        var recall = (Golden.Length - misses.Count) / (double)Golden.Length;
        Assert.True(recall >= 0.9, $"recall@3 = {recall:P0}; misses:{Environment.NewLine}{string.Join(Environment.NewLine, misses)}");
        Assert.True(misses.Count == 0, $"recall@3 = {recall:P0} (gate passes) but these regressed:{Environment.NewLine}{string.Join(Environment.NewLine, misses)}");
    }

    [Fact]
    public async Task Visibility_compiles_identically_to_sql_and_search()
    {
        await using var scope = await f.TenantScope(f.TestB);
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<LibDbContext>();
        var index = sp.GetRequiredService<LibSearchIndex>();
        var indexer = sp.GetRequiredService<LibIndexer>();
        var uow = sp.GetRequiredService<Epms.Kernel.Data.IUnitOfWork>();
        var now = DateTimeOffset.UtcNow;
        var ids = new Dictionary<string, Guid>();
        await uow.ExecuteAsync(async c =>
        {
            await db.Documents.Where(d => d.Code.StartsWith("VT-")).ExecuteDeleteAsync(c);
            foreach (var (name, facts) in VisibilityTable.Documents)
            {
                var d = new Document
                {
                    Id = Guid.CreateVersion7(), Code = "VT-" + name.ToUpperInvariant(), TypeCode = "POL", TitleEn = name, CategoryId = Guid.NewGuid(),
                    OwnerId = facts.OwnerId, DepartmentCode = facts.DepartmentCode, Classification = facts.Classification, Status = facts.Status,
                    Acl = [.. facts.Acl], ReviewerIds = [.. facts.ReviewerIds], AttestationRequired = facts.AttestationRequired, CreatedAt = now, UpdatedAt = now,
                };
                ids[name] = d.Id;
                db.Documents.Add(d);
            }
        }, default);
        await indexer.EnsureAsync(default);
        foreach (var d in await db.Documents.AsNoTracking().Where(d => d.Code.StartsWith("VT-")).ToListAsync()) await index.IndexAsync(await indexer.BuildAsync(d, default), default);

        foreach (var (viewerName, viewer) in VisibilityTable.Viewers)
        {
            var rule = VisibilityRule.For(viewer);
            var expected = VisibilityTable.Cases().Where(x => x.Viewer == viewerName && x.Visible).Select(x => x.Document).Order().ToList();

            var p = new List<(string Name, string[] Values)>();
            var sql = RuleCompiler.ToSql(rule, p);
#pragma warning disable EF1002, EF1003 // the predicate is built from constants and named parameters only
            var viaSql = await db.Documents.FromSqlRaw("SELECT d.* FROM lib.document d WHERE d.code LIKE 'VT-%' AND " + sql,
                p.Select(x => (object)new NpgsqlParameter(x.Name, x.Values)).ToArray()).Select(d => d.TitleEn!).ToListAsync();
#pragma warning restore EF1002, EF1003
            Assert.Equal(expected, viaSql.Order().ToList());

            var body = new JsonObject
            {
                ["size"] = 50, ["_source"] = new JsonArray("title_en"),
                ["query"] = new JsonObject { ["bool"] = new JsonObject { ["filter"] = new JsonArray(RuleCompiler.ToSearch(rule), new JsonObject { ["prefix"] = new JsonObject { ["code"] = "vt-" } }) } },
            };
            var res = await index.SearchAsync(body, default);
            var viaSearch = res["hits"]!["hits"]!.AsArray().Select(h => h!["_source"]!["title_en"]!.GetValue<string>()).Order().ToList();
            Assert.Equal(expected, viaSearch);
        }
    }

    // ── Bulk import ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Content_and_attachments_follow_document_visibility()
    {
        var sara = f.Client(user: Employee);
        var aup = await Json(await sara.GetAsync("/api/v1/lib/documents/POL-IT-0012/content"));
        Assert.Contains(aup.GetProperty("clauses").EnumerateArray(), c => c.GetProperty("number").GetString() == "3.5");
        var perDiem = await Json(await sara.GetAsync("/api/v1/lib/documents/POL-FN-0005/content"));
        var file = perDiem.GetProperty("attachments").EnumerateArray().Single(a => a.GetProperty("name").GetString() == "Per diem rates 2026.pdf");
        var fileId = file.GetProperty("fileId").GetString();

        // The seeded attachment is a real, clean file with a signed download link.
        var info = await Json(await sara.GetAsync($"/api/v1/lib/documents/POL-FN-0005/attachments/{fileId}"));
        Assert.Equal("clean", info.GetProperty("status").GetString());
        Assert.False(string.IsNullOrEmpty(info.GetProperty("downloadUrl").GetString()));
        // Another document's attachment id is not reachable through this document.
        Assert.Equal(HttpStatusCode.NotFound, (await sara.GetAsync($"/api/v1/lib/documents/POL-IT-0012/attachments/{fileId}")).StatusCode);
        // Restricted content is 404 for a reader outside the assignment, like the detail.
        Assert.Equal(HttpStatusCode.NotFound, (await f.Client(user: Compliance).GetAsync("/api/v1/lib/documents/POL-FN-0009/content")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.Client(user: PolicyAdmin).GetAsync("/api/v1/lib/documents/POL-FN-0009/content")).StatusCode);
    }

    [Fact]
    public async Task Adding_a_relation_does_not_count_as_a_view()
    {
        var admin = f.Client(user: PolicyAdmin);
        long Views(JsonElement d) => d.GetProperty("views").GetInt64();
        var before = Views(await Json(await admin.GetAsync("/api/v1/lib/documents/STD-IS-0002")));
        var rel = await Json(await admin.PostAsJsonAsync("/api/v1/lib/documents/STD-IS-0002/relations", new { target = "POL-IT-0012", kind = "references" }));
        Assert.Equal("out", rel.GetProperty("direction").GetString());
        var after = Views(await Json(await admin.GetAsync("/api/v1/lib/documents/STD-IS-0002")));
        Assert.Equal(before + 1, after); // only the second detail read counted
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/lib/relations/{rel.GetProperty("relationId").GetString()}")).StatusCode);
    }

    private static byte[] Workbook(IEnumerable<string?[]> rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("data");
        var r = 1;
        foreach (var row in rows)
        {
            for (var col = 0; col < row.Length; col++) ws.Cell(r, col + 1).SetValue(row[col] ?? "");
            r++;
        }
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static byte[] Zip(params (string Name, string Content)[] files)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (name, content) in files)
            {
                using var s = zip.CreateEntry(name).Open();
                s.Write(Encoding.UTF8.GetBytes(content));
            }
        return ms.ToArray();
    }

    private async Task<(string Id, JsonElement Dry)> DryRunAsync(HttpClient c, byte[] sheet, Guid zipId)
    {
        var fileId = await FilePipelineTests.UploadAsync(f, c, "legacy.xlsx", sheet, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        var job = await Json(await c.PostAsJsonAsync("/api/v1/kernel/imports", new { importerKey = DocumentImporter.ImporterKey, fileId }));
        var id = job.GetProperty("id").GetString()!;
        await Json(await c.PutAsJsonAsync($"/api/v1/kernel/imports/{id}/options", new { zipFileId = zipId }));
        return (id, await Json(await c.PostAsync($"/api/v1/kernel/imports/{id}/dry-run", null)));
    }

    [Fact]
    public async Task Document_import_reports_errors_and_warnings_imports_drafts_and_reruns_as_unchanged()
    {
        var c = f.Client(user: PolicyAdmin);
        var zipId = await FilePipelineTests.UploadAsync(f, c, "documents.zip", Zip(("guide1.txt", "Imported guide about forklift safety checks"), ("guide2.txt", "Second guide"), ("guide3.txt", "Third")), "application/zip");
        const string owner = "nawaf.albishi@nour.example";
        var rows = new List<string?[]>
        {
            new[] { "Title (English)", "Title (Arabic)", "Type code *", "Category *", "Department code *", "Owner e-mail *", "Classification", "Effective date", "Review every (months)", "File name in ZIP", "Summary (English)", "Summary (Arabic)", "Frameworks", "Tags", "Custom fields (key=value; …)" },
            new[] { "Imported Forklift Guide", "دليل الرافعات المستورد", "GDL", "ops", "OPS", owner, "internal", "2025-01-01", "36", "guide1.txt", null, null, null, "safety", null },
            new[] { "Imported Ladder Guide", null, "GDL", "ops", "OPS", owner, "internal", "2025-01-01", "36", "guide2.txt", null, null, null, null, null },
            new[] { "Imported Helmet Guide", "دليل الخوذ المستورد", "GDL", "nonexistent", "OPS", owner, "public", "2025-02-01", null, "guide3.txt", null, null, null, null, null },
            new[] { "Imported Ghost Guide", "دليل", "GDL", "ops", "OPS", "nobody@nour.example", "internal", "2025-01-01", null, null, null, null, null, null, null },
            new[] { "Imported Missing File Guide", "دليل", "GDL", "ops", "OPS", owner, "internal", "2025-01-01", null, "missing.pdf", null, null, null, null, null },
            new[] { "Imported Undated Guide", "دليل", "GDL", "ops", "OPS", owner, "internal", null, null, null, null, null, null, null, null },
            new[] { "Imported Unreferenced Policy", "سياسة", "POL", "ops", "OPS", owner, "internal", "2025-01-01", null, null, null, null, null, null, null },
        };

        var (id, dry) = await DryRunAsync(c, Workbook(rows), zipId);
        var counts = dry.GetProperty("counts");
        Assert.Equal(3, counts.GetProperty("create").GetInt32());
        Assert.Equal(4, counts.GetProperty("error").GetInt32());
        Assert.Equal(2, counts.GetProperty("warning").GetInt32());
        Assert.Equal(0, await f.ScalarAsync("SELECT count(*) FROM lib.document WHERE title_en LIKE 'Imported %'", f.Nour.Id, f.AppConnectionString));
        var issues = await Json(await c.GetAsync($"/api/v1/kernel/imports/{id}/errors"));
        Assert.Equal(["arabic_title_missing", "file_not_in_zip", "missing_effective_date", "missing_required_field", "owner_not_found", "unknown_category_mapped"],
            issues.EnumerateArray().Select(e => e.GetProperty("code").GetString()).Distinct().Order());

        Assert.Equal(HttpStatusCode.Accepted, (await c.PostAsync($"/api/v1/kernel/imports/{id}/commit", null)).StatusCode);
        await f.DrainJobsAsync();
        Assert.Equal(3, await f.ScalarAsync("SELECT count(*) FROM lib.document WHERE title_en LIKE 'Imported %' AND status = 'draft' AND NOT ever_approved", f.Nour.Id, f.AppConnectionString));
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM lib.document WHERE title_en = 'Imported Ladder Guide' AND translation_status = 'missing'", f.Nour.Id, f.AppConnectionString));
        Assert.Equal(3, await f.ScalarAsync("SELECT count(*) FROM lib.attachment_text a JOIN lib.document d ON d.id = a.document_id WHERE d.title_en LIKE 'Imported %'", f.Nour.Id, f.AppConnectionString));
        Assert.Equal(3, await f.ScalarAsync("SELECT count(*) FROM kernel.audit_event WHERE action = 'lib.document.imported'", f.Nour.Id, f.AppConnectionString));

        var dispatcher = ActivatorUtilities.CreateInstance<OutboxDispatcher>(f.Services);
        while (await dispatcher.DispatchTenantAsync(f.Nour.Id, default) > 0) { }
        await f.DrainJobsAsync();
        while (await dispatcher.DispatchTenantAsync(f.Nour.Id, default) > 0) { }
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Lib.ImportCompleted' AND payload->>'importId' = '{id}'", f.Nour.Id, f.AppConnectionString));

        var (_, again) = await DryRunAsync(c, Workbook(rows.Take(4)), zipId);
        Assert.Equal(0, again.GetProperty("counts").GetProperty("create").GetInt32());
        Assert.Equal(3, again.GetProperty("counts").GetProperty("unchanged").GetInt32());

        // Clean up so the seeded library stays as the demo expects.
        await f.ScalarAsync("WITH d AS (DELETE FROM lib.document WHERE title_en LIKE 'Imported %' RETURNING 1) SELECT count(*) FROM d", f.Nour.Id, f.AppConnectionString);
    }

    [Fact]
    public async Task Committing_an_import_without_a_dry_run_is_refused()
    {
        var c = f.Client(user: PolicyAdmin);
        var fileId = await FilePipelineTests.UploadAsync(f, c, "legacy.xlsx", Workbook([["Type code *"], ["GDL"]]), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        var job = await Json(await c.PostAsJsonAsync("/api/v1/kernel/imports", new { importerKey = DocumentImporter.ImporterKey, fileId }));
        var commit = await c.PostAsync($"/api/v1/kernel/imports/{job.GetProperty("id").GetString()}/commit", null);
        Assert.Equal(HttpStatusCode.Conflict, commit.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Client(user: Author).PostAsJsonAsync("/api/v1/kernel/imports", new { importerKey = DocumentImporter.ImporterKey, fileId })).StatusCode);
    }

    [Fact]
    public async Task Favourites_and_saved_views_are_personal()
    {
        var sara = f.Client(user: Employee);
        var favs = await Json(await sara.GetAsync("/api/v1/lib/me/favourites"));
        Assert.Equal(["POL-FN-0005", "POL-HR-0003", "POL-IT-0012"], favs.EnumerateArray().Select(x => x.GetProperty("code").GetString()).Order());
        var views = await Json(await sara.GetAsync("/api/v1/lib/me/saved-views?screen=library"));
        Assert.Equal(["Mine", "Security policies", "This month"], views.EnumerateArray().Select(v => v.GetProperty("name").GetString()).Order());
        var dup = await sara.PostAsJsonAsync("/api/v1/lib/me/saved-views", new { screen = "library", name = "security POLICIES", query = new { } });
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);
        // Omar only has his own seeded shortcut, never Sara's views.
        Assert.Equal(["Mine"], (await Json(await f.Client(user: Compliance).GetAsync("/api/v1/lib/me/saved-views?screen=library"))).EnumerateArray().Select(v => v.GetProperty("name").GetString()));
        // A favourite of a document the user can't see is a 404, never a silent leak.
        var dofa = (await Json(await f.Client(user: PolicyAdmin).GetAsync("/api/v1/lib/documents/POL-FN-0009"))).GetProperty("document").GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.NotFound, (await f.Client(user: Compliance).PostAsync($"/api/v1/lib/me/favourites/{dofa}", null)).StatusCode);
    }
}
