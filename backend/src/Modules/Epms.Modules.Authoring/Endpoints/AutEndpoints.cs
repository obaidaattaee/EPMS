using System.Security.Cryptography;
using System.Text;
using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Modules.Authoring.Application;
using Epms.Modules.Authoring.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Epms.Modules.Authoring.Endpoints;

public sealed record ExportBody(Guid? DocumentId, Guid? VersionId, string? Lang, string? Format, string? Watermark);
public sealed record ReplaceSourceBody(Guid? FileId);
public sealed record ResolveBody(bool Resolved);

/// <summary>M04 §6 under /api/v1/aut, plus the collaboration server's internal store hook under /api/v1/internal/aut.</summary>
internal static class AutEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var aut = app.MapGroup("/api/v1/aut").WithTags("aut").RequireUser();

        // ── Drafts (wizard, new version) ──
        aut.MapPost("/drafts", async (CreateDraftRequest body, DraftService s, CancellationToken ct) =>
        {
            var r = await s.CreateAsync(body, ct);
            return Results.Created($"/api/v1/aut/editor/{r.Code}", r);
        }).WithName("CreateDraft");
        aut.MapPost("/documents/{documentId:guid}/new-draft", async (Guid documentId, DraftService s, CancellationToken ct) =>
            Results.Ok(await s.NewVersionAsync(documentId, ct))).WithName("CreateNewVersionDraft");

        // ── Editor ──
        aut.MapGet("/editor/{code}", async (string code, string? lang, HttpContext http, ContentService s, CancellationToken ct) =>
        {
            var v = await s.EditorAsync(code, lang, ct);
            ETags.Set(http, v.Variant.Etag);
            return Results.Ok(v);
        }).WithName("GetEditor");
        aut.MapGet("/versions/{versionId:guid}/variants/{lang}", async (Guid versionId, string lang, HttpContext http, ContentService s, CancellationToken ct) =>
        {
            var v = await s.VariantAsync(versionId, lang, ct);
            ETags.Set(http, v.Variant.Etag);
            return Results.Ok(v);
        }).WithName("GetVariant");
        aut.MapPut("/versions/{versionId:guid}/variants/{lang}", async (Guid versionId, string lang, SaveContentRequest body, HttpContext http, ContentService s,
            CancellationToken ct) =>
        {
            var v = await s.SaveAsync(versionId, lang, body, http.Request.Headers.IfMatch.ToString(), ct);
            ETags.Set(http, v.Variant.Etag);
            return Results.Ok(v);
        }).WithName("SaveVariant");
        aut.MapGet("/versions/{versionId:guid}/submit-checks", async (Guid versionId, ContentService s, CancellationToken ct) =>
            Results.Ok(await s.SubmitChecksAsync(versionId, ct))).WithName("GetSubmitChecks");
        aut.MapPost("/versions/{versionId:guid}/ai-decisions", async (Guid versionId, AiDecisionRequest body, ContentService s, CancellationToken ct) =>
        {
            await s.AiDecisionAsync(versionId, body, ct);
            return Results.NoContent();
        }).WithName("RecordAiDecision");
        aut.MapPut("/versions/{versionId:guid}/coauthors", async (Guid versionId, CoAuthorsRequest body, ContentService s, CancellationToken ct) =>
            Results.Ok(await s.SetCoAuthorsAsync(versionId, body, ct))).WithName("SetCoAuthors");
        aut.MapPost("/variants/{variantId:guid}/collab-token", async (Guid variantId, ContentService s, CancellationToken ct) =>
            Results.Ok(await s.CollabTokenAsync(variantId, ct))).WithName("GetCollabToken");

        aut.MapGet("/images/{fileId:guid}/url", async (Guid fileId, ContentService s, CancellationToken ct) =>
            Results.Ok(await s.ImageUrlAsync(fileId, ct))).WithName("GetImageUrl");

        // ── Uploaded source (AUT-02) ──
        aut.MapGet("/versions/{versionId:guid}/variants/{lang}/preview", async (Guid versionId, string lang, SourceService s, CancellationToken ct) =>
            Results.Ok(await s.PreviewAsync(versionId, lang, ct))).WithName("GetSourcePreview");
        aut.MapPut("/versions/{versionId:guid}/variants/{lang}/source", async (Guid versionId, string lang, ReplaceSourceBody body, SourceService s,
            ContentService c, CancellationToken ct) =>
        {
            await s.ReplaceAsync(versionId, lang, body.FileId ?? Guid.Empty, ct);
            return Results.Ok(await c.VariantAsync(versionId, lang, ct));
        }).WithName("ReplaceSource");
        aut.MapPost("/versions/{versionId:guid}/variants/{lang}/convert", async (Guid versionId, string lang, SourceService s, CancellationToken ct) =>
            Results.Ok(await s.ConvertAsync(versionId, lang, ct))).WithName("ConvertSource");

        // ── Comments (AUT-05) ──
        aut.MapGet("/variants/{variantId:guid}/threads", async (Guid variantId, CommentService s, CancellationToken ct) =>
            Results.Ok(await s.ListAsync(variantId, ct))).WithName("ListThreads");
        aut.MapPost("/variants/{variantId:guid}/threads", async (Guid variantId, NewThreadRequest body, CommentService s, CancellationToken ct) =>
            Results.Ok(await s.CreateThreadAsync(variantId, body, ct))).WithName("CreateThread");
        aut.MapPost("/threads/{threadId:guid}/comments", async (Guid threadId, CommentRequest body, CommentService s, CancellationToken ct) =>
            Results.Ok(await s.ReplyAsync(threadId, body, ct))).WithName("ReplyToThread");
        aut.MapPut("/threads/{threadId:guid}/resolved", async (Guid threadId, ResolveBody body, CommentService s, CancellationToken ct) =>
            Results.Ok(await s.ResolveAsync(threadId, body.Resolved, ct))).WithName("ResolveThread");
        aut.MapPatch("/comments/{commentId:guid}", async (Guid commentId, CommentRequest body, CommentService s, CancellationToken ct) =>
        {
            await s.EditAsync(commentId, body, ct);
            return Results.NoContent();
        }).WithName("EditComment");
        aut.MapDelete("/comments/{commentId:guid}", async (Guid commentId, CommentService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(commentId, ct);
            return Results.NoContent();
        }).WithName("DeleteComment");

        // ── Attachments (AUT-06) ──
        aut.MapGet("/versions/{versionId:guid}/attachments", async (Guid versionId, AttachmentService s, CancellationToken ct) =>
            Results.Ok(await s.ListForUserAsync(versionId, ct))).WithName("ListAttachments");
        aut.MapPost("/versions/{versionId:guid}/attachments", async (Guid versionId, AddAttachmentRequest body, AttachmentService s, CancellationToken ct) =>
            Results.Ok(await s.AddAsync(versionId, body, ct))).WithName("AddAttachment");
        aut.MapPatch("/attachments/{attachmentId:guid}", async (Guid attachmentId, PatchAttachmentRequest body, AttachmentService s, CancellationToken ct) =>
            Results.Ok(await s.PatchAsync(attachmentId, body, ct))).WithName("PatchAttachment");
        aut.MapDelete("/attachments/{attachmentId:guid}", async (Guid attachmentId, AttachmentService s, CancellationToken ct) =>
        {
            await s.RemoveAsync(attachmentId, ct);
            return Results.NoContent();
        }).WithName("RemoveAttachment");

        // ── Export (AUT-07) ──
        aut.MapPost("/exports", async (ExportBody body, IExportService s, CancellationToken ct) =>
            Results.Ok(await s.RequestAsync(new ExportRequest(body.DocumentId ?? Guid.Empty, body.VersionId, body.Lang ?? "en", body.Format ?? "pdf", body.Watermark), ct)))
            .WithName("RequestExport");
        aut.MapGet("/exports/{exportId:guid}", async (Guid exportId, IExportService s, CancellationToken ct) =>
            Results.Ok(await s.GetAsync(exportId, ct))).WithName("GetExport");

        // ── Templates (AUT-03) and settings ──
        aut.MapGet("/templates", async (TemplateService s, CancellationToken ct) => Results.Ok(await s.ListTypesAsync(ct))).WithName("ListTemplateTypes");
        aut.MapGet("/templates/active/{typeCode}", async (string typeCode, TemplateService s, CancellationToken ct) =>
            await s.GetActiveAsync(typeCode, ct) is { } t ? Results.Ok(t) : Results.NoContent()).WithName("GetActiveTemplate");
        // AUT-09: a framework's domains (with control counts) for "From a framework template"; 204 when frameworks aren't enabled.
        aut.MapGet("/framework-templates/{key}", async (string key, IPermissionService permissions, IEnumerable<IFrameworkTemplateSource> sources, CancellationToken ct) =>
        {
            permissions.Require(Epms.Modules.Lib.Contracts.LibPermissions.Edit);
            if (sources.LastOrDefault() is not { } source) return Results.NoContent();
            var o = await source.OutlineAsync(key, null, ct) ?? throw new NotFoundException("framework_not_found");
            return Results.Ok(new
            {
                o.Key, o.Short, o.NameEn, o.NameAr, controls = o.Domains.Sum(d => d.Controls.Count), maxControls = DraftService.MaxFrameworkControls,
                domains = o.Domains.Select(d => new { d.Code, d.NameEn, d.NameAr, controls = d.Controls.Count }),
            });
        }).WithName("GetFrameworkTemplate");
        aut.MapGet("/templates/{id:guid}", async (Guid id, TemplateService s, CancellationToken ct) =>
            await s.GetAsync(id, ct) is { } t ? Results.Ok(t) : throw new NotFoundException()).WithName("GetTemplate");
        aut.MapPost("/templates", async (SaveTemplateRequest body, TemplateService s, CancellationToken ct) =>
            Results.Ok(await s.CreateAsync(body, ct))).WithName("CreateTemplate");
        aut.MapPut("/templates/{id:guid}", async (Guid id, SaveTemplateRequest body, TemplateService s, CancellationToken ct) =>
            Results.Ok(await s.UpdateAsync(id, body, ct))).WithName("UpdateTemplate");
        aut.MapGet("/settings", async (HttpContext http, SettingsService s, CancellationToken ct) =>
        {
            var r = await s.GetAsync(ct);
            ETags.Set(http, r.Version);
            return Results.Ok(r);
        }).WithName("GetAutSettings");
        aut.MapPut("/settings", async (AutSettingsRequest body, HttpContext http, SettingsService s, CancellationToken ct) =>
        {
            var r = await s.UpdateAsync(body, http.Request.Headers.IfMatch.ToString(), ct);
            ETags.Set(http, r.Version);
            return Results.Ok(r);
        }).WithName("UpdateAutSettings");

        // ── Internal: the collaboration server (shared key, never exposed through the public ingress) ──
        var internalGroup = app.MapGroup("/api/v1/internal/aut").WithTags("internal").ExcludeFromDescription().AddEndpointFilter(InternalKeyFilter);
        internalGroup.MapGet("/variants/{variantId:guid}/state", async (Guid variantId, ContentService s, CancellationToken ct) =>
            Results.Ok(await s.LoadStateAsync(variantId, ct))).WithName("LoadCollabState");
        internalGroup.MapPut("/variants/{variantId:guid}/state", async (Guid variantId, StateSaveRequest body, ContentService s, CancellationToken ct) =>
            Results.Ok(new { changed = await s.SaveStateAsync(variantId, body, ct) })).WithName("StoreCollabState");
    }

    private static async ValueTask<object?> InternalKeyFilter(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var expected = ctx.HttpContext.RequestServices.GetRequiredService<IOptions<AutOptions>>().Value.InternalKey;
        var given = ctx.HttpContext.Request.Headers["X-Internal-Key"].ToString();
        if (string.IsNullOrEmpty(expected) ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(given)))
            return Results.Problem(statusCode: 401, title: "unauthorized");
        return await next(ctx);
    }
}
