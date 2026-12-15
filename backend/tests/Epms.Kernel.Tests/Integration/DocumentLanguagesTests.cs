using System.Net.Http.Json;
using System.Text.Json;

namespace Epms.Kernel.Tests.Integration;

/// <summary>G-M06-1: a second language is added to a draft from Edit details (PATCH languages) and the editor and translation overview show it.</summary>
[Collection("epms")]
public sealed class DocumentLanguagesTests(EpmsFixture f)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    [Fact]
    public async Task Adding_arabic_in_edit_details_makes_it_a_translation_language()
    {
        var t = f.TestB.Id;
        await f.ScalarAsync($"INSERT INTO adm.category (id, tenant_id, key, name_en, name_ar, created_at, updated_at) SELECT gen_random_uuid(), '{t}', 'lang-lab', 'Language lab', 'مختبر اللغات', now(), now() WHERE NOT EXISTS (SELECT 1 FROM adm.category WHERE tenant_id = '{t}' AND key = 'lang-lab')");
        await f.ScalarAsync($"INSERT INTO adm.org_unit (id, tenant_id, code, name_en, name_ar, created_at, updated_at) SELECT gen_random_uuid(), '{t}', 'GLAB', 'Language lab', 'مختبر اللغات', now(), now() WHERE NOT EXISTS (SELECT 1 FROM adm.org_unit WHERE tenant_id = '{t}' AND code = 'GLAB')");
        var author = f.Client(tenant: "test-b", user: "u03");
        var catalog = await author.GetFromJsonAsync<JsonElement>("/api/v1/lib/catalog");
        var category = catalog.GetProperty("categories").EnumerateArray().First(x => x.GetProperty("key").GetString() == "lang-lab").GetProperty("id").GetGuid();
        var created = await Json(await author.PostAsJsonAsync("/api/v1/aut/drafts", new
        {
            typeCode = "POL", start = "template",
            meta = new { titleEn = "Language lab policy", titleAr = "سياسة مختبر اللغات", categoryId = category, departmentCode = "GLAB", classification = "internal", masterLanguage = "en" },
        }));
        var code = created.GetProperty("code").GetString()!;
        var editor = await Json(await author.GetAsync($"/api/v1/aut/editor/{code}"));
        Assert.Equal(["en"], editor.GetProperty("document").GetProperty("languages").EnumerateArray().Select(x => x.GetString()));

        var patch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/lib/documents/{created.GetProperty("documentId").GetGuid()}") { Content = JsonContent.Create(new { languages = new[] { "en", "ar" } }) };
        patch.Headers.TryAddWithoutValidation("If-Match", $"\"v{editor.GetProperty("document").GetProperty("version").GetInt64()}\"");
        await Json(await author.SendAsync(patch));

        var after = await Json(await author.GetAsync($"/api/v1/aut/editor/{code}"));
        Assert.Equal(["en", "ar"], after.GetProperty("document").GetProperty("languages").EnumerateArray().Select(x => x.GetString()));
        // The translation can now be started for Arabic, which the document requires.
        var versionId = created.GetProperty("versionId").GetGuid();
        await Json(await author.PostAsJsonAsync($"/api/v1/loc/versions/{versionId}/translations", new { language = "ar" }));
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM loc.translation WHERE tenant_id = '{t}' AND version_id = '{versionId}' AND language = 'ar' AND required"));
    }
}
