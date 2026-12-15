using Epms.Modules.Authoring.Application;
using Epms.Modules.Authoring.Infrastructure;
using Microsoft.Extensions.Options;

namespace Epms.Modules.Authoring.Tests;

/// <summary>FS-M17-2 (M04 side): an unreachable or hung Gotenberg is reported as <see cref="PdfUnavailableException"/> (job error pdf_unavailable).</summary>
public sealed class RendererTests
{
    private sealed class Throwing(Exception e) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromException<HttpResponseMessage>(e);
    }

    private static GotenbergRenderer Renderer(Exception e) =>
        new(new HttpClient(new Throwing(e)), Options.Create(new AutOptions { GotenbergUrl = "http://gotenberg:3000" }));

    [Fact]
    public async Task Unreachable_or_timed_out_gotenberg_is_pdf_unavailable()
    {
        await Assert.ThrowsAsync<PdfUnavailableException>(() => Renderer(new HttpRequestException("Name or service not known")).HtmlToPdfAsync("<p/>", "", "", default));
        await Assert.ThrowsAsync<PdfUnavailableException>(() => Renderer(new TaskCanceledException("timeout")).DocxToPdfAsync([1], "a.docx", default));
    }
}
