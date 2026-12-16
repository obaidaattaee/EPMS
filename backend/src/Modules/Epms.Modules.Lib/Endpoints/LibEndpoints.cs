using Epms.Kernel.Api;
using Epms.Kernel.Files;
using Epms.Kernel.Security;
using Epms.Modules.Lib.Application;
using Epms.Modules.Lib.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Epms.Modules.Lib.Endpoints;

/// <summary>
/// M03 §6, under /api/v1/lib. Thin endpoints: bind → service (which checks permission keys and visibility) → result.
/// Bulk import runs on the kernel import pipeline (importer "lib.documents"), so it has no endpoints of its own here.
/// </summary>
internal static class LibEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var lib = app.MapGroup("/api/v1/lib").WithTags("lib").RequireUser();

        lib.MapGet("/catalog", async (CatalogService s, CancellationToken ct) => Results.Ok(await s.GetAsync(ct))).WithName("GetLibCatalog");

        // ── Documents ──
        lib.MapGet("/documents", async ([AsParameters] DocumentQuery q, DocumentService s, CancellationToken ct) =>
            Results.Ok(await s.ListAsync(q, ct))).WithName("ListDocuments").RequireApiScope("documents.read");
        lib.MapGet("/documents/status-counts", async ([AsParameters] DocumentQuery q, DocumentService s, CancellationToken ct) =>
            Results.Ok(await s.StatusCountsAsync(q, ct))).WithName("GetDocumentStatusCounts");
        lib.MapGet("/documents/category-counts", async ([AsParameters] DocumentQuery q, DocumentService s, CancellationToken ct) =>
            Results.Ok(await s.CategoryCountsAsync(q, ct))).WithName("GetDocumentCategoryCounts");
        lib.MapGet("/documents/{idOrCode}", async (string idOrCode, HttpContext http, DocumentService s, CancellationToken ct) =>
        {
            var d = await s.DetailAsync(idOrCode, ct);
            ETags.Set(http, d.Document.Version);
            return Results.Ok(d);
        }).WithName("GetDocument").RequireApiScope("documents.read");
        lib.MapGet("/documents/{idOrCode}/content", async (string idOrCode, DocumentService s, CancellationToken ct) =>
            Results.Ok(await s.ContentAsync(idOrCode, ct))).WithName("GetDocumentContent");
        lib.MapGet("/documents/{idOrCode}/attachments/{fileId:guid}", async (string idOrCode, Guid fileId, IFileService files, DocumentService s, CancellationToken ct) =>
            Results.Ok(await s.AttachmentAsync(idOrCode, fileId, files, ct))).WithName("GetDocumentAttachment");
        lib.MapPost("/documents", async (CreateDocumentRequest body, DocumentService s, CancellationToken ct) =>
        {
            var created = await s.CreateAsync(body, ct);
            return Results.Created($"/api/v1/lib/documents/{created.Code}", created);
        }).WithName("CreateDocument").RequireApiScope("documents.write");
        lib.MapPatch("/documents/{id:guid}", async (Guid id, PatchDocumentRequest body, HttpContext http, DocumentService s, CancellationToken ct) =>
        {
            var d = await s.PatchAsync(id, body, http.Request.Headers.IfMatch.ToString(), ct);
            ETags.Set(http, d.Document.Version);
            return Results.Ok(d);
        }).WithName("PatchDocument");
        lib.MapDelete("/documents/{id:guid}", async (Guid id, DocumentService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(id, ct);
            return Results.NoContent();
        }).WithName("DeleteDocument");
        lib.MapPut("/documents/{id:guid}/restricted-assignment", async (Guid id, AssignmentRequest body, IDocumentVisibility v, DocumentService s, CancellationToken ct) =>
        {
            await v.SetRestrictedAssignmentAsync(id, body.UserIds ?? [], body.GroupIds ?? [], ct);
            return Results.Ok(await s.DetailAsync(id.ToString(), ct));
        }).WithName("SetRestrictedAssignment");

        // ── Relations (LIB-07) ──
        lib.MapGet("/documents/{idOrCode}/relations", async (string idOrCode, DocumentService s, CancellationToken ct) =>
            Results.Ok(await s.RelationsAsync(idOrCode, ct))).WithName("ListDocumentRelations");
        lib.MapPost("/documents/{idOrCode}/relations", async (string idOrCode, AddRelationRequest body, DocumentService s, CancellationToken ct) =>
            Results.Ok(await s.AddRelationAsync(idOrCode, body, ct))).WithName("AddDocumentRelation");
        lib.MapDelete("/relations/{relId:guid}", async (Guid relId, DocumentService s, CancellationToken ct) =>
        {
            await s.RemoveRelationAsync(relId, ct);
            return Results.NoContent();
        }).WithName("RemoveDocumentRelation");

        // ── Search (LIB-05) ──
        lib.MapGet("/search", async (string? q, [FromQuery] string[]? type, [FromQuery] string[]? cat, [FromQuery] string[]? lang,
            [FromQuery] string[]? status, string? cursor, int? limit, SearchService s, CancellationToken ct) =>
            Results.Ok(await s.SearchAsync(new SearchQuery(q, type, cat, lang, status, cursor, limit), ct))).WithName("SearchDocuments");
        lib.MapGet("/search/suggest", async (string? q, SearchService s, CancellationToken ct) =>
            Results.Ok(await s.SuggestAsync(q, ct))).WithName("SuggestDocuments");

        // ── Personal (LIB-09) ──
        lib.MapGet("/me/favourites", async (PersonalService s, CancellationToken ct) => Results.Ok(await s.FavouritesAsync(ct))).WithName("ListFavourites");
        lib.MapPost("/me/favourites/{documentId:guid}", async (Guid documentId, PersonalService s, CancellationToken ct) =>
        {
            await s.AddFavouriteAsync(documentId, ct);
            return Results.NoContent();
        }).WithName("AddFavourite");
        lib.MapDelete("/me/favourites/{documentId:guid}", async (Guid documentId, PersonalService s, CancellationToken ct) =>
        {
            await s.RemoveFavouriteAsync(documentId, ct);
            return Results.NoContent();
        }).WithName("RemoveFavourite");
        lib.MapGet("/me/recent", async (int? limit, PersonalService s, CancellationToken ct) => Results.Ok(await s.RecentAsync(limit, ct))).WithName("ListRecent");
        lib.MapGet("/me/saved-views", async (string? screen, PersonalService s, CancellationToken ct) =>
            Results.Ok(await s.SavedViewsAsync(screen, ct))).WithName("ListSavedViews");
        lib.MapPost("/me/saved-views", async (SavedViewRequest body, PersonalService s, CancellationToken ct) =>
        {
            var v = await s.CreateSavedViewAsync(body, ct);
            return Results.Created($"/api/v1/lib/me/saved-views/{v.Id}", v);
        }).WithName("CreateSavedView");
        lib.MapPut("/me/saved-views/{id:guid}", async (Guid id, SavedViewRequest body, PersonalService s, CancellationToken ct) =>
            Results.Ok(await s.UpdateSavedViewAsync(id, body, ct))).WithName("UpdateSavedView");
        lib.MapDelete("/me/saved-views/{id:guid}", async (Guid id, PersonalService s, CancellationToken ct) =>
        {
            await s.DeleteSavedViewAsync(id, ct);
            return Results.NoContent();
        }).WithName("DeleteSavedView");
    }
}
