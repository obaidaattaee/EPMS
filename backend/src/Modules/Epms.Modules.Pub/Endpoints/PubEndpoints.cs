using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Pub.Application;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Pub.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Epms.Modules.Pub.Endpoints;

public sealed record AudiencePreviewRequest(IReadOnlyList<AudienceLine> Rules, bool Dynamic = true, Guid? DocumentId = null);
public sealed record RetireRequest(string Reason, DateOnly? EffectiveOn, int? MassConfirm);
public sealed record CancelRetirementRequest(string? Reason);
public sealed record PublicLinkRequest(string? Slug);

/// <summary>Publishing endpoints under /api/v1/pub (M09 §6) and the public page API (PUB-07).</summary>
internal static class PubEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var pub = app.MapGroup("/api/v1/pub").WithTags("pub").RequireUser();

        pub.MapGet("/documents/{docId:guid}/publish-draft", async (Guid docId, PublishingService s, CancellationToken ct) => Results.Ok(await s.DraftAsync(docId, ct)))
            .WithName("GetPublishDraft");
        pub.MapGet("/date-label", (DateOnly date, string? lang, PublishingService s, IPermissionService p) =>
        {
            p.Require(PubPermissions.PublishRetire);
            return Results.Ok(new { label = s.DateLabel(date, lang == "ar" ? "ar" : "en") });
        }).WithName("GetPublishDateLabel");
        pub.MapPost("/audience/preview", async (AudiencePreviewRequest body, AudienceService s, IPermissionService p, IDocumentCatalogue docs, CancellationToken ct) =>
        {
            p.Require(PubPermissions.PublishRetire);
            var classification = body.DocumentId is { } id ? (await docs.GetAsync(id, ct))?.Classification ?? Classifications.Internal : Classifications.Internal;
            return Results.Ok(await s.CountAsync(body.Rules, classification, ct));
        }).WithName("PreviewAudience");
        pub.MapPost("/validate", async (PublishRequest body, PublishingService s, CancellationToken ct) => Results.Ok(await s.ValidateAsync(body, ct)))
            .WithName("ValidatePublication");
        pub.MapPost("/publications", async (PublishRequest body, PublishingService s, CancellationToken ct) =>
        {
            var r = await s.PublishAsync(body, ct);
            return Results.Created($"/api/v1/pub/publications/{r.PublicationId}", r);
        }).WithName("Publish");
        pub.MapGet("/publications/{id:guid}", async (Guid id, PublicationReader s, CancellationToken ct) => Results.Ok(await s.GetForScreenAsync(id, ct)))
            .WithName("GetPublication");
        pub.MapPost("/publications/{id:guid}/cancel", async (Guid id, PublishingService s, CancellationToken ct) =>
        {
            await s.CancelAsync(id, ct);
            return Results.NoContent();
        }).WithName("CancelPublication");
        pub.MapGet("/publications/{id:guid}/members", async (Guid id, string? cursor, int? limit, PublicationReader s, CancellationToken ct) =>
            Results.Ok(await s.MembersPageAsync(id, cursor, limit ?? 50, ct))).WithName("ListAudienceMembers");
        pub.MapGet("/documents/{docId:guid}/status", async (Guid docId, PublicationReader s, CancellationToken ct) => Results.Ok(await s.DocumentStatusAsync(docId, ct)))
            .WithName("GetPublicationStatus");
        pub.MapPost("/documents/{docId:guid}/retire", async (Guid docId, RetireRequest body, RetirementService s, ICalendar calendar, CancellationToken ct) =>
            Results.Ok(await s.RetireAsync(docId, body.Reason ?? "", body.EffectiveOn ?? calendar.Today, body.MassConfirm, ct))).WithName("RetireDocument");
        pub.MapPost("/retirements/{id:guid}/undo", async (Guid id, RetirementService s, CancellationToken ct) =>
        {
            await s.UndoRetireAsync(id, ct);
            return Results.NoContent();
        }).WithName("UndoRetirement");
        pub.MapPost("/retirements/{id:guid}/cancel", async (Guid id, CancelRetirementRequest body, RetirementService s, CancellationToken ct) =>
        {
            await s.CancelScheduledAsync(id, body.Reason, ct);
            return Results.NoContent();
        }).WithName("CancelScheduledRetirement");
        pub.MapPost("/documents/{docId:guid}/withdraw", async (Guid docId, WithdrawRequest body, PublishingService s, CancellationToken ct) =>
        {
            await s.WithdrawAsync(docId, body, ct);
            return Results.NoContent();
        }).WithName("WithdrawDocument");
        pub.MapGet("/external/documents", async (PublicationReader s, CancellationToken ct) => Results.Ok(await s.ExternalDocumentsAsync(ct)))
            .WithName("ListExternalDocuments");
        pub.MapPost("/documents/{docId:guid}/public-link", async (Guid docId, PublicLinkRequest body, PublicLinkService s, CancellationToken ct) =>
            Results.Ok(await s.CreateAsync(docId, body.Slug, ct))).WithName("SavePublicLink");
        pub.MapDelete("/documents/{docId:guid}/public-link", async (Guid docId, PublicLinkService s, CancellationToken ct) =>
        {
            await s.DisableAsync(docId, ct);
            return Results.NoContent();
        }).WithName("DisablePublicLink");

        // ── PUB-07: public document, no session (flag pub.public; 404 for anything not public) ──
        app.MapGet("/api/v1/public/{tenant}/docs/{slug}", async (string tenant, string slug, PublicLinkService s, CancellationToken ct) =>
            Results.Ok(await s.ReadAsync(tenant, slug, ct))).AllowAnonymous().WithTags("pub").WithName("ReadPublicDocument");

        // ── Development only: end an undo window or reach a scheduled time now (demo script step 6, E2E) ──
        if (app.ServiceProvider.GetRequiredService<IHostEnvironment>().IsDevelopment())
        {
            pub.MapPost("/dev/retirements/{id:guid}/expire", async (Guid id, PubDbContext db, IUnitOfWork uow, RetirementService s, IPermissionService p, CancellationToken ct) =>
            {
                p.Require(PubPermissions.PublishRetire);
                var moved = await uow.ExecuteAsync(c => db.Retirements.Where(r => r.Id == id).ExecuteUpdateAsync(u => u
                    .SetProperty(r => r.RequestedAt, r => r.RequestedAt.AddMinutes(-11)).SetProperty(r => r.UndoUntil, r => r.UndoUntil.AddMinutes(-11)), c), ct);
                if (moved == 0) throw new NotFoundException("retirement_not_found");
                await s.CommitAsync(id, ct);
                return Results.NoContent();
            }).WithName("DevExpireRetirement").ExcludeFromDescription();
            pub.MapPost("/dev/publications/{id:guid}/go", async (Guid id, PubDbContext db, IUnitOfWork uow, GoLiveJob job, IClock clock, IPermissionService p, CancellationToken ct) =>
            {
                p.Require(PubPermissions.PublishRetire);
                var now = clock.UtcNow;
                if (!await db.Publications.AnyAsync(x => x.Id == id, ct)) throw new NotFoundException("publication_not_found");
                await uow.ExecuteAsync(c => db.Publications.Where(x => x.Id == id && x.Status == PublicationStatuses.Scheduled)
                    .ExecuteUpdateAsync(u => u.SetProperty(x => x.EffectiveAt, now), c), ct);
                return Results.Ok(new { published = await job.RunAsync(id, ct) });
            }).WithName("DevRunScheduledPublication").ExcludeFromDescription();
        }
    }
}
