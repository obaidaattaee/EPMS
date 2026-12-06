using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Epms.Modules.Versions.Endpoints;

/// <summary>Draft endpoints under /api/v1/ver (M04 skeleton; M05 adds the version list, compare and restore).</summary>
internal static class VerEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var ver = app.MapGroup("/api/v1/ver").WithTags("ver").RequireUser();
        ver.MapGet("/documents/{documentId:guid}/draft", async (Guid documentId, IDocumentCatalogue docs, IVersionQueries versions, CancellationToken ct) =>
        {
            if (await docs.GetForUserAsync(documentId, ct) is null) throw new NotFoundException("document_not_found");
            return await versions.GetDraftAsync(documentId, ct) is { } v ? Results.Ok(v) : Results.NoContent();
        }).WithName("GetDocumentDraft");
    }
}
