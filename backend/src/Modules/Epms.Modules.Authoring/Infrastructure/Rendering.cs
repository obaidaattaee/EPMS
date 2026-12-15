using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using Epms.Modules.Authoring.Application;
using Microsoft.Extensions.Options;

namespace Epms.Modules.Authoring.Infrastructure;

/// <summary>Gotenberg 8: Chromium for HTML → PDF (correct Arabic shaping), LibreOffice for DOCX → PDF previews.</summary>
internal sealed class GotenbergRenderer(HttpClient http, IOptions<AutOptions> options) : IDocumentRenderer
{
    private Uri Url(string path) => new(new Uri(options.Value.GotenbergUrl.TrimEnd('/') + "/"), path);

    public async Task<byte[]> HtmlToPdfAsync(string html, string header, string footer, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        Add(form, "index.html", html, "text/html");
        Add(form, "header.html", header, "text/html");
        Add(form, "footer.html", footer, "text/html");
        form.Add(new StringContent("8.27"), "paperWidth");
        form.Add(new StringContent("11.7"), "paperHeight");
        form.Add(new StringContent("1.1"), "marginTop");
        form.Add(new StringContent("0.9"), "marginBottom");
        form.Add(new StringContent("0.75"), "marginLeft");
        form.Add(new StringContent("0.75"), "marginRight");
        form.Add(new StringContent("true"), "printBackground");
        return await PostAsync("forms/chromium/convert/html", form, ct);
    }

    public async Task<byte[]> DocxToPdfAsync(byte[] docx, string name, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(docx);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.wordprocessingml.document");
        form.Add(file, "files", "source.docx");
        return await PostAsync("forms/libreoffice/convert", form, ct);
    }

    private static void Add(MultipartFormDataContent form, string name, string content, string type)
    {
        var part = new StringContent(content, Encoding.UTF8);
        part.Headers.ContentType = new MediaTypeHeaderValue(type) { CharSet = "utf-8" };
        form.Add(part, "files", name);
    }

    private async Task<byte[]> PostAsync(string path, MultipartFormDataContent form, CancellationToken ct)
    {
        HttpResponseMessage response;
        try { response = await http.PostAsync(Url(path), form, ct); }
        // Converter unreachable or too slow: a clear code the export job and UI surface (FS-M17-2).
        catch (HttpRequestException e) { throw new PdfUnavailableException($"Gotenberg {path} unreachable", e); }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested) { throw new PdfUnavailableException($"Gotenberg {path} timed out", e); }
        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Gotenberg {path} returned {(int)response.StatusCode}");
            return await response.Content.ReadAsByteArrayAsync(ct);
        }
    }
}

/// <summary>The PDF converter can't be reached; exports fail with <c>pdf_unavailable</c>.</summary>
public sealed class PdfUnavailableException(string message, Exception inner) : Exception(message, inner);

/// <summary>The brand fonts (OFL) embedded in the assembly, inlined as data URIs so exports render offline and identically.</summary>
public static class ExportFonts
{
    private static readonly Lazy<string> Css = new(Build);

    public static string FontFaceCss() => Css.Value;

    public static byte[]? Read(string file)
    {
        var asm = typeof(ExportFonts).Assembly;
        var name = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(file, StringComparison.OrdinalIgnoreCase));
        if (name is null) return null;
        using var s = asm.GetManifestResourceStream(name)!;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static string Build()
    {
        var sb = new StringBuilder();
        void Face(string family, string file, int weight)
        {
            if (Read(file) is not { } bytes) return;
            sb.Append("@font-face{font-family:'").Append(family).Append("';font-weight:").Append(weight)
              .Append(";font-style:normal;src:url(data:font/woff2;base64,").Append(Convert.ToBase64String(bytes)).Append(") format('woff2');}");
        }
        Face("Almarai", "almarai-arabic-400.woff2", 400);
        Face("Almarai", "almarai-arabic-700.woff2", 700);
        Face("Figtree", "figtree-latin-400.woff2", 400);
        Face("Figtree", "figtree-latin-600.woff2", 600);
        Face("Figtree", "figtree-latin-700.woff2", 700);
        Face("Source Code Pro", "source-code-pro-latin-400.woff2", 400);
        return sb.ToString();
    }

    internal static Assembly Assembly => typeof(ExportFonts).Assembly;
}
