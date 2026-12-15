using Epms.Kernel.Api;
using Epms.Modules.Att.Application;
using Microsoft.Extensions.Configuration;

namespace Epms.Modules.Att.Tests;

/// <summary>FS-M17-2: an unreachable or hung PDF converter fails fast with 503 pdf_unavailable (shared by M10, M15, M17 and M18 exports).</summary>
public sealed class PdfRendererTests
{
    private sealed class Throwing(Exception e) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromException<HttpResponseMessage>(e);
    }

    private static Contracts.IPdfRenderer Renderer(Exception e) =>
        new EvidencePdf(new HttpClient(new Throwing(e)), new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Epms:Aut:GotenbergUrl"] = "http://gotenberg:3000" }).Build());

    [Fact]
    public async Task Unreachable_converter_is_pdf_unavailable()
    {
        var e = await Assert.ThrowsAsync<EpmsProblemException>(() => Renderer(new HttpRequestException("Name or service not known")).RenderAsync("<p/>", "", default));
        Assert.Equal(503, e.Status);
        Assert.Equal("pdf_unavailable", e.Code);
    }

    [Fact]
    public async Task Timed_out_converter_is_pdf_unavailable_but_caller_cancellation_is_not()
    {
        var e = await Assert.ThrowsAsync<EpmsProblemException>(() => Renderer(new TaskCanceledException("timeout")).RenderAsync("<p/>", "", default));
        Assert.Equal("pdf_unavailable", e.Code);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Renderer(new TaskCanceledException("cancelled")).RenderAsync("<p/>", "", cts.Token));
    }
}
