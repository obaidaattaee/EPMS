using System.Text.Json.Nodes;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Epms.Modules.Authoring.Application;
using Epms.Modules.Authoring.Infrastructure;

namespace Epms.Modules.Authoring.Tests;

/// <summary>Branded export building blocks: the PDF's HTML parts and the Word package (valid, numbered, watermarked, RTL).</summary>
public sealed class ExportTests
{
    private static readonly JsonObject Content = JsonNode.Parse("""
        {"type":"doc","content":[
          {"type":"section","attrs":{"key":"purpose","stableKey":"s1"},"content":[
            {"type":"heading","attrs":{"level":1},"content":[{"type":"text","text":"Purpose"}]},
            {"type":"clause","attrs":{"stableKey":"c1"},"content":[{"type":"text","text":"Protect company data."},{"type":"footnote","attrs":{"text":"See PRC-IS-0007"}}]},
            {"type":"bulletList","content":[{"type":"listItem","content":[{"type":"paragraph","content":[{"type":"text","text":"Laptops"}]}]}]},
            {"type":"table","content":[{"type":"tableRow","content":[{"type":"tableHeader","content":[{"type":"paragraph","content":[{"type":"text","text":"Role"}]}]},
              {"type":"tableCell","content":[{"type":"paragraph","content":[{"type":"text","text":"CISO"}]}]}]}]}]},
          {"type":"section","attrs":{"key":"statements","stableKey":"s2"},"content":[
            {"type":"heading","attrs":{"level":1},"content":[{"type":"text","text":"Statements"}]},
            {"type":"clause","attrs":{"stableKey":"c2"},"content":[{"type":"text","text":"Use MFA","marks":[{"type":"link","attrs":{"href":"https://nour.example/mfa"}}]}]},
            {"type":"clause","attrs":{"stableKey":"c3"},"content":[{"type":"text","text":"يجب الإبلاغ خلال ساعة واحدة"}]}]}]}
        """)!.AsObject();

    private static ExportModel Model(string lang = "en", string watermark = Watermarks.Draft, string status = "draft") =>
        new(lang, "docx", watermark, "Nour Holding Co.", "POL-IT-0012", lang == "ar" ? "سياسة الاستخدام المقبول" : "Acceptable Use Policy", "v4.0 draft",
            status, status == "published" ? new DateOnly(2026, 10, 1) : null, "internal", "Uncontrolled when printed · Nour Holding Co.", null, null, null,
            Content, new Dictionary<string, string>());

    [Fact]
    public void Pdf_html_carries_the_header_footer_watermark_and_fonts()
    {
        var (body, header, footer) = ExportHtml.Compose(Model());
        Assert.Contains("class=\"wm\"", body, StringComparison.Ordinal);
        Assert.Contains("DRAFT", body, StringComparison.Ordinal);
        Assert.Contains("Not yet effective", body, StringComparison.Ordinal);
        Assert.Contains("@font-face", body, StringComparison.Ordinal);
        Assert.Contains("font/woff2;base64,", body, StringComparison.Ordinal); // fonts are embedded, nothing is fetched
        Assert.Contains("Nour Holding Co. · POL-IT-0012 · v4.0 draft · Draft", header, StringComparison.Ordinal);
        Assert.Contains("class=\"pageNumber\"", footer, StringComparison.Ordinal);
        Assert.Contains("class=\"totalPages\"", footer, StringComparison.Ordinal);
        Assert.Contains("Uncontrolled when printed", footer, StringComparison.Ordinal);
    }

    [Fact]
    public void Published_exports_say_controlled_copy_and_the_effective_date()
    {
        var (body, header, _) = ExportHtml.Compose(Model(watermark: Watermarks.ControlledCopy, status: "published"));
        Assert.Contains("Controlled copy", body, StringComparison.Ordinal);
        Assert.DoesNotContain(">DRAFT<", body, StringComparison.Ordinal);
        Assert.Contains("1 October 2026", header, StringComparison.Ordinal);
        var (none, _, _) = ExportHtml.Compose(Model(watermark: Watermarks.None, status: "published"));
        Assert.DoesNotContain("class=\"wm", none, StringComparison.Ordinal);
    }

    [Fact]
    public void Arabic_pdf_is_right_to_left_in_arabic_wording()
    {
        var (body, header, footer) = ExportHtml.Compose(Model("ar"));
        Assert.Contains("<html lang=\"ar\" dir=\"rtl\">", body, StringComparison.Ordinal);
        Assert.Contains("مسودة", body, StringComparison.Ordinal);
        // Chromium drops the template's <body>, so the direction must sit on the wrapper that holds the rows (mirrored header/footer).
        Assert.Contains("<div class=\"hf\" dir=\"rtl\">", header, StringComparison.Ordinal);
        Assert.Contains("<div class=\"hf\" dir=\"rtl\">", footer, StringComparison.Ordinal);
        Assert.Contains("صفحة", footer, StringComparison.Ordinal);
        Assert.DoesNotContain("}}", header, StringComparison.Ordinal);
    }

    [Fact]
    public void Word_export_is_a_valid_package_with_numbering_watermark_and_page_fields()
    {
        var bytes = DocxWriter.Write(Model());
        using var ms = new MemoryStream(bytes);
        using var doc = WordprocessingDocument.Open(ms, false);
        var errors = new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Microsoft365).Validate(doc).Select(e => $"{e.Path?.XPath}: {e.Description}").ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        var text = doc.MainDocumentPart!.Document!.Body!.InnerText;
        Assert.Contains("1.", text, StringComparison.Ordinal);
        Assert.Contains("2.2", text, StringComparison.Ordinal);
        Assert.Contains("Protect company data.", text, StringComparison.Ordinal);
        Assert.Contains("See PRC-IS-0007", text, StringComparison.Ordinal); // footnotes as notes at the end
        var header = doc.MainDocumentPart.HeaderParts.Single().Header!.OuterXml;
        Assert.Contains("DRAFT", header, StringComparison.Ordinal);
        Assert.Contains("POL-IT-0012", header, StringComparison.Ordinal);
        var footer = doc.MainDocumentPart.FooterParts.Single().Footer!.OuterXml;
        Assert.Contains("NUMPAGES", footer, StringComparison.Ordinal);
        Assert.Single(doc.MainDocumentPart.HyperlinkRelationships);
        Assert.NotNull(doc.MainDocumentPart.NumberingDefinitionsPart);
    }

    [Fact]
    public void Arabic_word_export_is_bidi()
    {
        var bytes = DocxWriter.Write(Model("ar"));
        using var ms = new MemoryStream(bytes);
        using var doc = WordprocessingDocument.Open(ms, false);
        Assert.Empty(new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Microsoft365).Validate(doc));
        Assert.Contains("<w:bidi", doc.MainDocumentPart!.Document!.OuterXml, StringComparison.Ordinal);
        Assert.Contains("<w:rtl", doc.MainDocumentPart.Document.OuterXml, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_is_extracted_from_word_files_and_bad_files_yield_nothing()
    {
        var x = new TextExtractor();
        var text = x.Extract("policy.docx", DocxWriter.Write(Model()));
        Assert.Contains("Protect company data.", text, StringComparison.Ordinal);
        Assert.Contains("يجب الإبلاغ خلال ساعة واحدة", text, StringComparison.Ordinal);
        Assert.Equal("", x.Extract("broken.docx", "PK not really a zip"u8.ToArray()));
        Assert.Equal("", x.Extract("broken.pdf", "%PDF-1.7 truncated"u8.ToArray()));
        var html = x.ToHtml(DocxWriter.Write(Model()));
        Assert.Contains("Protect company data.", html.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void Brand_fonts_are_embedded() =>
        Assert.All(new[] { "almarai-arabic-400.woff2", "almarai-arabic-700.woff2", "figtree-latin-400.woff2", "source-code-pro-latin-400.woff2" },
            f => Assert.NotNull(ExportFonts.Read(f)));
}
