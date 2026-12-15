using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Loc.Application;
using Epms.Modules.Loc.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Epms.Modules.Loc.Endpoints;

public sealed record StartTranslationRequest(string Language);
/// <summary>A translated clause: plain <c>text</c>, or inline rich <c>content</c> (ProseMirror inline nodes) that keeps marks and footnotes (G-M06-2).</summary>
public sealed record ClauseTextRequest(string? Text, System.Text.Json.Nodes.JsonArray? Content = null);

/// <summary>Translation endpoints under /api/v1/loc (M06 §6).</summary>
internal static class LocEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var loc = app.MapGroup("/api/v1/loc").WithTags("loc").RequireUser();

        loc.MapGet("/versions/{versionId:guid}/translations", async (Guid versionId, TranslationService svc, CancellationToken ct) =>
            Results.Ok(await svc.OverviewAsync(versionId, ct))).WithName("ListTranslations");

        loc.MapGet("/documents/{documentId:guid}/translations", async (Guid documentId, TranslationService svc, CancellationToken ct) =>
            Results.Ok(await svc.OverviewForDocumentAsync(documentId, ct))).WithName("ListDocumentTranslations");

        loc.MapPost("/versions/{versionId:guid}/translations", async (Guid versionId, StartTranslationRequest body, TranslationService svc, CancellationToken ct) =>
            Results.Ok(await svc.StartAsync(versionId, body.Language, ct))).WithName("StartTranslation");

        loc.MapGet("/versions/{versionId:guid}/translations/{lang}/grid", async (Guid versionId, string lang, bool? onlyFlagged, HttpContext http,
            TranslationService svc, CancellationToken ct) => Grid(http, await svc.GridAsync(versionId, lang, onlyFlagged == true, ct))).WithName("GetTranslationGrid");

        loc.MapPut("/translations/{id:guid}/clauses/{key}", async (Guid id, string key, ClauseTextRequest body, HttpContext http, TranslationService svc,
            CancellationToken ct) => Grid(http, await svc.SetTextAsync(id, key, body.Text, body.Content, ct))).WithName("SetTranslationClause");

        loc.MapPost("/translations/{id:guid}/clauses/{key}/mark-updated", async (Guid id, string key, [FromHeader(Name = "If-Match")] string? ifMatch,
            HttpContext http, TranslationService svc, CancellationToken ct) => Grid(http, await svc.MarkUpdatedAsync(id, key, ifMatch, ct))).WithName("MarkClauseUpdated");

        loc.MapPost("/translations/{id:guid}/clauses/{key}/confirm", async (Guid id, string key, [FromHeader(Name = "If-Match")] string? ifMatch,
            HttpContext http, TranslationService svc, CancellationToken ct) => Grid(http, await svc.ConfirmAsync(id, key, ifMatch, ct))).WithName("ConfirmClause");

        loc.MapPost("/translations/{id:guid}/clauses/{key}/remove", async (Guid id, string key, [FromHeader(Name = "If-Match")] string? ifMatch,
            HttpContext http, TranslationService svc, CancellationToken ct) => Grid(http, await svc.RemoveAsync(id, key, ifMatch, ct))).WithName("RemoveTranslationClause");

        loc.MapPost("/translations/{id:guid}/mark-current", async (Guid id, [FromHeader(Name = "If-Match")] string? ifMatch, HttpContext http,
            TranslationService svc, CancellationToken ct) => Grid(http, await svc.MarkCurrentAsync(id, ifMatch, ct))).WithName("MarkTranslationCurrent");

        loc.MapGet("/documents/{documentId:guid}/reader-language", async (Guid documentId, string? lang, IDocumentCatalogue docs, IReaderLanguage reader,
            CancellationToken ct) =>
        {
            if (await docs.GetForUserAsync(documentId, ct) is null) throw new NotFoundException("document_not_found");
            return Results.Ok(await reader.ResolveAsync(documentId, lang, ct));
        }).WithName("GetReaderLanguage");

        loc.MapGet("/versions/{versionId:guid}/publish-gate", async (Guid versionId, IPermissionService permissions, IVersionAccess access,
            ILocalizationGate gate, CancellationToken ct) =>
        {
            if (!await access.CanSeeAsync(versionId, ct)) throw new NotFoundException("version_not_found");
            if (!permissions.Has(LibPermissions.PublishRetire) && !permissions.Has(LibPermissions.Edit)) throw new EpmsProblemException(403, "forbidden");
            return Results.Ok(await gate.CanPublishAsync(versionId, ct));
        }).WithName("GetPublishGate");
    }

    private static IResult Grid(HttpContext http, TranslationGrid grid)
    {
        ETags.Set(http, grid.Etag);
        return Results.Ok(grid);
    }
}
