using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Epms.Modules.Authoring.Application;
using Mammoth;
using UglyToad.PdfPig;

namespace Epms.Modules.Authoring.Infrastructure;

/// <summary>Plain text of Word (OpenXML) and PDF (PdfPig) files for search; DOCX → HTML with Mammoth for "Convert to editable".</summary>
internal sealed class TextExtractor : ITextExtractor, Epms.Modules.Lib.Contracts.IAttachmentTextExtractor
{
    private const int MaxChars = 1_000_000;

    public string Extract(string name, byte[] content)
    {
        try
        {
            var text = name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase) ? Docx(content)
                : name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? Pdf(content) : "";
            return text.Length > MaxChars ? text[..MaxChars] : text;
        }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
        {
            return ""; // unreadable files stay searchable by metadata only
        }
    }

    private static string Docx(byte[] content)
    {
        using var ms = new MemoryStream(content);
        using var doc = WordprocessingDocument.Open(ms, false);
        var body = doc.MainDocumentPart?.Document?.Body;
        if (body is null) return "";
        var sb = new StringBuilder();
        foreach (var p in body.Descendants<Paragraph>())
        {
            var t = p.InnerText;
            if (t.Length > 0) sb.AppendLine(t);
        }
        return sb.ToString();
    }

    private static string Pdf(byte[] content)
    {
        using var doc = PdfDocument.Open(content);
        var sb = new StringBuilder();
        foreach (var page in doc.GetPages()) sb.AppendLine(page.Text);
        return sb.ToString();
    }

    public ConvertResult ToHtml(byte[] docx)
    {
        using var ms = new MemoryStream(docx);
        var result = new DocumentConverter().ConvertToHtml(ms);
        return new ConvertResult(result.Value, result.Warnings.ToList());
    }
}
