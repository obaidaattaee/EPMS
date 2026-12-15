using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// G-M04-1 (AUT-09): "From a framework template" in the new-document wizard builds one section per framework domain and one clause per control,
/// and maps each clause to its control as partial coverage when the author may map the document. Runs in tenant "test-b" with its own framework.
/// </summary>
[Collection("epms")]
public sealed class FrameworkTemplateTests(EpmsFixture f)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private HttpClient C(string user, string? permissions = null, string? roles = null)
    {
        var c = f.Client(tenant: "test-b", user: user, roles: roles);
        if (permissions is not null) c.DefaultRequestHeaders.Add("X-Dev-Permissions", permissions);
        return c;
    }

    private async Task<string> FrameworkAsync()
    {
        var admin = C("u05", "cmp.manage_mapping");
        var shortCode = "FT" + Guid.NewGuid().ToString("N")[..5].ToUpperInvariant();
        var fw = await Json(await admin.PostAsJsonAsync("/api/v1/frameworks", new
        {
            @short = shortCode, nameEn = "Template framework", nameAr = "إطار القالب", authorityEn = "Test", authorityAr = "اختبار", version = "1.0",
            kind = "regulatory", color = "#00869B",
        }));
        var id = fw.GetProperty("id").GetGuid();
        foreach (var (domain, controls) in new[] { ("gov", new[] { "G-1", "G-2" }), ("ops", new[] { "O-1" }) })
        {
            var dom = (await Json(await admin.PostAsJsonAsync($"/api/v1/frameworks/{id}/domains", new { code = domain, nameEn = $"Domain {domain}", nameAr = $"مجال {domain}" })))
                .GetProperty("id").GetGuid();
            foreach (var code in controls)
                await Json(await admin.PostAsJsonAsync($"/api/v1/frameworks/{id}/controls", new { code, domainId = dom, titleEn = $"Control {code} title", titleAr = "ضابط", textEn = "Requirement" }));
        }
        return fw.GetProperty("key").GetString()!;
    }

    private async Task<object> MetaAsync(HttpClient c, string title)
    {
        var t = f.TestB.Id;
        await f.ScalarAsync($"INSERT INTO adm.category (id, tenant_id, key, name_en, name_ar, created_at, updated_at) SELECT gen_random_uuid(), '{t}', 'fw-lab', 'Framework lab', 'مختبر الأطر', now(), now() WHERE NOT EXISTS (SELECT 1 FROM adm.category WHERE tenant_id = '{t}' AND key = 'fw-lab')");
        await f.ScalarAsync($"INSERT INTO adm.org_unit (id, tenant_id, code, name_en, name_ar, created_at, updated_at) SELECT gen_random_uuid(), '{t}', 'FLAB', 'Framework lab', 'مختبر الأطر', now(), now() WHERE NOT EXISTS (SELECT 1 FROM adm.org_unit WHERE tenant_id = '{t}' AND code = 'FLAB')");
        var catalog = await c.GetFromJsonAsync<JsonElement>("/api/v1/lib/catalog");
        var category = catalog.GetProperty("categories").EnumerateArray().First(x => x.GetProperty("key").GetString() == "fw-lab").GetProperty("id").GetGuid();
        return new { titleEn = title, titleAr = "سياسة من إطار", categoryId = category, departmentCode = "FLAB", classification = "internal", masterLanguage = "en" };
    }

    private Task<long> Count(string sql) => f.ScalarAsync(sql.Replace("{t}", f.TestB.Id.ToString()));

    [Fact]
    public async Task A_framework_template_creates_a_section_per_domain_and_maps_each_clause()
    {
        var key = await FrameworkAsync();
        var author = C("u03", "cmp.manage_mapping");

        var outline = await Json(await author.GetAsync($"/api/v1/aut/framework-templates/{key}"));
        Assert.Equal(3, outline.GetProperty("controls").GetInt32());
        Assert.Equal(["gov", "ops"], outline.GetProperty("domains").EnumerateArray().Select(d => d.GetProperty("code").GetString()));

        var created = await Json(await author.PostAsJsonAsync("/api/v1/aut/drafts", new
        {
            typeCode = "POL", start = "framework", frameworkTemplateId = key, meta = await MetaAsync(author, "Framework template policy"),
        }));
        var (doc, version) = (created.GetProperty("documentId").GetGuid(), created.GetProperty("versionId").GetGuid());
        // One clause per control under its domain, with the code and title as the starting text.
        Assert.Equal(3, await Count($"SELECT count(*) FROM aut.clause c JOIN aut.content_variant v ON v.id = c.variant_id WHERE v.tenant_id = '{{t}}' AND v.version_id = '{version}' AND NOT c.is_heading AND c.section_key LIKE 'fw_%'"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM aut.clause c JOIN aut.content_variant v ON v.id = c.variant_id WHERE v.tenant_id = '{{t}}' AND v.version_id = '{version}' AND c.text_plain = 'G-1 — Control G-1 title'"));
        // Each clause is mapped to its control as partial coverage, and the document is tagged with the framework.
        Assert.Equal(3, await Count($"SELECT count(*) FROM cmp.mapping WHERE tenant_id = '{{t}}' AND document_id = '{doc}' AND coverage = 'partial' AND clause_stable_key IS NOT NULL"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM lib.document WHERE tenant_id = '{{t}}' AND id = '{doc}' AND '{key}' = ANY(framework_ids)"));

        // One domain only.
        var narrowed = await Json(await author.PostAsJsonAsync("/api/v1/aut/drafts", new
        {
            typeCode = "POL", start = "framework", frameworkTemplateId = $"{key}/ops", meta = await MetaAsync(author, "Operations only policy"),
        }));
        Assert.Equal(1, await Count($"SELECT count(*) FROM cmp.mapping WHERE tenant_id = '{{t}}' AND document_id = '{narrowed.GetProperty("documentId").GetGuid()}'"));
    }

    [Fact]
    public async Task Without_mapping_rights_the_draft_is_built_but_not_mapped_and_an_unknown_framework_is_refused()
    {
        var key = await FrameworkAsync();
        // An editor without cmp.manage_mapping (the employee bundle plus doc.edit only).
        var author = C("u03", "doc.edit,doc.view_drafts", roles: "employee");
        var created = await Json(await author.PostAsJsonAsync("/api/v1/aut/drafts", new
        {
            typeCode = "POL", start = "framework", frameworkTemplateId = key, meta = await MetaAsync(author, "Unmapped framework policy"),
        }));
        Assert.Equal(3, await Count($"SELECT count(*) FROM aut.clause c JOIN aut.content_variant v ON v.id = c.variant_id WHERE v.tenant_id = '{{t}}' AND v.version_id = '{created.GetProperty("versionId").GetGuid()}' AND NOT c.is_heading AND c.section_key LIKE 'fw_%'"));
        Assert.Equal(0, await Count($"SELECT count(*) FROM cmp.mapping WHERE tenant_id = '{{t}}' AND document_id = '{created.GetProperty("documentId").GetGuid()}'"));

        var unknown = await author.PostAsJsonAsync("/api/v1/aut/drafts", new
        {
            typeCode = "POL", start = "framework", frameworkTemplateId = "no-such-framework", meta = await MetaAsync(author, "Ghost framework policy"),
        });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode); // validation_failed on frameworkTemplateId, like the wizard's other fields
        Assert.Equal(HttpStatusCode.NotFound, (await author.GetAsync("/api/v1/aut/framework-templates/no-such-framework")).StatusCode);
    }
}
