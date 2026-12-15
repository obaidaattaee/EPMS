using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Epms.Modules.Lib.Application;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// G-M03-1 (LIB-05): Word and PDF attachments of a draft and the Word/PDF files of a bulk import are text-indexed with the M04 extractor
/// (OpenXML / PdfPig), so their words find the document. Scanned images without a text layer wait for OCR (M23).
/// </summary>
[Collection("epms")]
public sealed class AttachmentTextTests(EpmsFixture f)
{
    private const string DocxType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private static byte[] Docx(string text)
    {
        using var ms = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            main.Document = new Document(new Body(new Paragraph(new Run(new Text(text)))));
        }
        return ms.ToArray();
    }

    private static string Phrase() => "zephyr" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>A category and a department of its own in test-b, so nothing here touches the nour demo data.</summary>
    private async Task LabAsync()
    {
        var t = f.TestB.Id;
        await f.ScalarAsync($"INSERT INTO adm.category (id, tenant_id, key, name_en, name_ar, created_at, updated_at) SELECT gen_random_uuid(), '{t}', 'att-lab', 'Attachment lab', 'مختبر المرفقات', now(), now() WHERE NOT EXISTS (SELECT 1 FROM adm.category WHERE tenant_id = '{t}' AND key = 'att-lab')");
        await f.ScalarAsync($"INSERT INTO adm.org_unit (id, tenant_id, code, name_en, name_ar, created_at, updated_at) SELECT gen_random_uuid(), '{t}', 'ALAB', 'Attachment lab', 'مختبر المرفقات', now(), now() WHERE NOT EXISTS (SELECT 1 FROM adm.org_unit WHERE tenant_id = '{t}' AND code = 'ALAB')");
    }

    [Fact]
    public async Task A_word_attachment_on_a_draft_is_extracted_and_found_by_search()
    {
        var t = f.TestB.Id;
        await LabAsync();
        var author = f.Client(tenant: "test-b", user: "u03");
        var catalog = await author.GetFromJsonAsync<JsonElement>("/api/v1/lib/catalog");
        var category = catalog.GetProperty("categories").EnumerateArray().First(x => x.GetProperty("key").GetString() == "att-lab").GetProperty("id").GetGuid();
        var created = await Json(await author.PostAsJsonAsync("/api/v1/aut/drafts", new
        {
            typeCode = "POL", start = "template",
            meta = new { titleEn = "Attachment lab policy", titleAr = "سياسة مختبر المرفقات", categoryId = category, departmentCode = "ALAB", classification = "internal", masterLanguage = "en" },
        }));
        var versionId = created.GetProperty("versionId").GetGuid();
        var code = created.GetProperty("code").GetString()!;

        var phrase = Phrase();
        var fileId = await FilePipelineTests.UploadAsync(f, author, "appendix-b.docx", Docx($"Appendix B lists the {phrase} procedure."), DocxType, "aut");
        await Json(await author.PostAsJsonAsync($"/api/v1/aut/versions/{versionId}/attachments", new { fileId, kind = "appendix" }));

        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM aut.attachment WHERE tenant_id = '{t}' AND version_id = '{versionId}' AND file_name = 'appendix-b.docx' AND extracted_text LIKE '%{phrase}%'"));
        var hits = await Json(await author.GetAsync($"/api/v1/lib/search?q={phrase}"));
        var hit = hits.GetProperty("items").EnumerateArray().Single(h => h.GetProperty("code").GetString() == code);
        Assert.Equal("appendix-b.docx", hit.GetProperty("attachment").GetString());

        // A plain image has no text to index and is left empty (not an error).
        var png = await FilePipelineTests.UploadAsync(f, author, "diagram.png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], "image/png", "aut");
        await Json(await author.PostAsJsonAsync($"/api/v1/aut/versions/{versionId}/attachments", new { fileId = png, kind = "diagram" }));
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM aut.attachment WHERE tenant_id = '{t}' AND version_id = '{versionId}' AND file_name = 'diagram.png' AND extracted_text = ''"));
    }

    [Fact]
    public async Task Word_files_of_a_bulk_import_are_text_indexed()
    {
        await LabAsync();
        var c = f.Client(tenant: "test-b", user: "u05");
        c.DefaultRequestHeaders.Add("X-Dev-Permissions", "config.documents");
        var phrase = Phrase();
        using var zipStream = new MemoryStream();
        using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create, true))
        {
            await using var s = zip.CreateEntry("legacy-guide.docx").Open();
            s.Write(Docx($"Forklifts need the {phrase} check every shift."));
        }
        var zipId = await FilePipelineTests.UploadAsync(f, c, "documents.zip", zipStream.ToArray(), "application/zip");
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("data");
        string[] header = ["title_en", "title_ar", "type", "category", "department", "owner_email", "classification", "effective_date", "file_name"];
        string[] row = [$"Extracted guide {phrase}", "دليل مستخرج", "POL", "att-lab", "ALAB", "u03@test-b.example", "internal", "2025-01-01", "legacy-guide.docx"];
        for (var i = 0; i < header.Length; i++) { ws.Cell(1, i + 1).SetValue(header[i]); ws.Cell(2, i + 1).SetValue(row[i]); }
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        var sheet = await FilePipelineTests.UploadAsync(f, c, "legacy.xlsx", ms.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        var job = await Json(await c.PostAsJsonAsync("/api/v1/kernel/imports", new { importerKey = DocumentImporter.ImporterKey, fileId = sheet }));
        var id = job.GetProperty("id").GetString()!;
        await Json(await c.PutAsJsonAsync($"/api/v1/kernel/imports/{id}/options", new { zipFileId = zipId }));
        Assert.Equal(1, (await Json(await c.PostAsync($"/api/v1/kernel/imports/{id}/dry-run", null))).GetProperty("counts").GetProperty("create").GetInt32());
        try
        {
            Assert.Equal(HttpStatusCode.Accepted, (await c.PostAsync($"/api/v1/kernel/imports/{id}/commit", null)).StatusCode);
            await f.DrainJobsAsync();
            Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM lib.attachment_text a JOIN lib.document d ON d.id = a.document_id WHERE d.tenant_id = '{f.TestB.Id}' AND d.title_en = 'Extracted guide {phrase}' AND a.text LIKE '%Forklifts need the {phrase} check%'"));
        }
        finally
        {
            await f.ScalarAsync($"WITH d AS (DELETE FROM lib.document WHERE tenant_id = '{f.TestB.Id}' AND title_en = 'Extracted guide {phrase}' RETURNING 1) SELECT count(*) FROM d");
        }
    }
}
