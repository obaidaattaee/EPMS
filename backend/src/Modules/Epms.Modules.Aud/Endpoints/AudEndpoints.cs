using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Aud.Application;
using Epms.Modules.Aud.Contracts;
using Epms.Modules.Aud.Domain;
using Epms.Modules.Aud.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Epms.Modules.Aud.Endpoints;

public sealed record SavedViewBody(string? Name, JsonElement? Filters);
public sealed record SavedViewDto(Guid Id, string Name, JsonElement Filters);

/// <summary>Audit log under /api/v1/audit and evidence packs under /api/v1/evidence (M18 §6). Permissions and scopes are checked in the services.</summary>
internal static class AudEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var a = app.MapGroup("/api/v1/audit").WithTags("audit").RequireUser();

        AuditFilter Filter(string? action, string? actor, string? objectType, string? objectId, DateTimeOffset? from, DateTimeOffset? to, string? ip, string? q,
            bool? includeAuditReads, bool? operatorOnly, string? family) =>
            new(action, actor, objectType, objectId, from, to, ip, q, includeAuditReads ?? false, operatorOnly ?? false, family);

        a.MapGet("/events", async (string? action, string? actor, string? objectType, string? objectId, DateTimeOffset? from, DateTimeOffset? to, string? ip, string? q,
                bool? includeAuditReads, bool? operatorOnly, string? family, string? cursor, int? limit, AuditQueries queries, CancellationToken ct) =>
            Results.Ok(await queries.ExplorerAsync(Filter(action, actor, objectType, objectId, from, to, ip, q, includeAuditReads, operatorOnly, family), cursor, limit ?? 50, ct)))
            .WithName("SearchAuditEvents").WithMetadata(new ReadAuditMetadata(RecordsOwn: true, UnlessQuery: "cursor"));
        a.MapGet("/events/{id:guid}", async (Guid id, AuditQueries queries, CancellationToken ct) => Results.Ok(await queries.DetailAsync(id, ct))).WithName("GetAuditEvent").WithMetadata(new ReadAuditMetadata(RecordsOwn: true));
        a.MapGet("/actions", async (AuditQueries queries, CancellationToken ct) => Results.Ok(new { items = await queries.ActionsAsync(ct) })).WithName("ListAuditActions");
        a.MapGet("/status", async (AuditQueries queries, CancellationToken ct) => Results.Ok(await queries.StatusAsync(ct))).WithName("GetAuditStatus");
        a.MapGet("/volume", async (int? days, AuditQueries queries, TenantTime time, CancellationToken ct) =>
            Results.Ok(await queries.VolumeAsync(days ?? 30, time.Zone.Id, ct))).WithName("GetAuditVolume");

        // Verify now (AUD-02): a full recompute inline when the chain is up to 1M events (seconds), else the incremental check inline and the full
        // recompute queued (202 either way; the status carries the result).
        a.MapPost("/verify", async (AudAccess access, ChainService chain, AuditQueries queries, IAuditChainVerifier verifier, IJobScheduler jobs, ITenantContext tenant,
            IClock clock, CancellationToken ct) =>
        {
            access.RequireVerify();
            var full = (await verifier.HeadAsync(ct)).Seq <= ChainService.InlineFullLimit;
            await chain.VerifyAsync(full, announce: true, ct);
            if (!full) jobs.EnqueueForTenant<VerifyFullJob>(tenant.TenantId, "aud.verify-full:manual:" + clock.UtcNow.ToUnixTimeSeconds() / 60, new VerifyArgs(true));
            return Results.Accepted("/api/v1/audit/status", await queries.StatusAsync(ct));
        }).WithName("VerifyAuditChainNow");

        a.MapPost("/exports", async (AuditExportRequest body, AuditExports exports, CancellationToken ct) =>
        {
            var r = await exports.RequestAsync(body, ct);
            return Results.Accepted($"/api/v1/audit/exports/{r.Id}", r);
        }).WithName("ExportAuditEvents");
        a.MapGet("/exports/{id:guid}", async (Guid id, AuditExports exports, CancellationToken ct) => Results.Ok(await exports.GetAsync(id, ct))).WithName("GetAuditExport");

        a.MapGet("/anchors", async (DateOnly? from, DateOnly? to, AudAccess access, AnchorService anchors, CancellationToken ct) =>
        {
            access.RequireVerify();
            return Results.Ok(new { items = await anchors.ListAsync(from, to, ct) });
        }).WithName("ListAuditAnchors");
        a.MapGet("/anchors/{date}", async (DateOnly date, AudAccess access, AnchorService anchors, CancellationToken ct) =>
        {
            access.RequireVerify();
            var (bytes, name) = await anchors.DownloadAsync(date, ct);
            return Results.File(bytes, "application/json", name);
        }).WithName("DownloadAuditAnchor");
        // Development only: write today's anchor now (demo; aud.anchor runs daily at 00:15 tenant time).
        a.MapPost("/anchors/run", async (AudAccess access, AnchorService anchors, IHostEnvironment env, CancellationToken ct) =>
        {
            if (!env.IsDevelopment()) throw new NotFoundException();
            access.RequireVerify();
            return Results.Ok(AnchorService.Dto(await anchors.AnchorAsync(null, ct)));
        }).WithName("RunAuditAnchor");

        // Saved explorer views (per person).
        a.MapGet("/views", async (AudAccess access, AudDbContext db, CancellationToken ct) =>
        {
            access.RequireView();
            var me = access.Me;
            var rows = await db.Views.AsNoTracking().Where(v => v.OwnerId == me).OrderBy(v => v.Name).ToListAsync(ct);
            return Results.Ok(new { items = rows.Select(v => new SavedViewDto(v.Id, v.Name, JsonSerializer.Deserialize<JsonElement>(v.Filters))) });
        }).WithName("ListSavedAuditViews");
        a.MapPost("/views", async (SavedViewBody body, AudAccess access, AudDbContext db, IUnitOfWork uow, IClock clock, CancellationToken ct) =>
        {
            access.RequireView();
            var name = body.Name?.Trim() ?? "";
            if (name.Length is 0 or > 80) throw new ValidationFailedException(new Dictionary<string, string[]> { ["name"] = ["required"] });
            var filters = body.Filters is { ValueKind: JsonValueKind.Object } f ? f.GetRawText() : "{}";
            if (filters.Length > 4000) throw new ValidationFailedException(new Dictionary<string, string[]> { ["filters"] = ["too_long"] });
            var me = access.Me;
            var row = new SavedAuditView { Id = Guid.CreateVersion7(), OwnerId = me, Name = name, Filters = filters, CreatedAt = clock.UtcNow };
            await uow.ExecuteAsync(async c =>
            {
                if (await db.Views.AnyAsync(v => v.OwnerId == me && v.Name == name, c)) throw new ConflictException("view_name_taken");
                db.Views.Add(row);
            }, ct);
            return Results.Created($"/api/v1/audit/views/{row.Id}", new SavedViewDto(row.Id, row.Name, JsonSerializer.Deserialize<JsonElement>(row.Filters)));
        }).WithName("CreateSavedAuditView");
        a.MapDelete("/views/{id:guid}", async (Guid id, AudAccess access, AudDbContext db, IUnitOfWork uow, CancellationToken ct) =>
        {
            var me = access.Me;
            await uow.ExecuteAsync(async c =>
            {
                var v = await db.Views.FirstOrDefaultAsync(x => x.Id == id && x.OwnerId == me, c) ?? throw new NotFoundException();
                db.Views.Remove(v);
            }, ct);
            return Results.NoContent();
        }).WithName("DeleteSavedAuditView");

        // Elevated access (IAM-06).
        var e = a.MapGroup("/elevated-access");
        e.MapGet("", async (ElevatedService s, CancellationToken ct) => Results.Ok(await s.ListAsync(ct))).WithName("ListElevatedAccess");
        e.MapGet("/active", async (ElevatedService s, CancellationToken ct) => Results.Ok(await s.MineActiveAsync(ct))).WithName("GetMyActiveElevation").WithMetadata(ReadAuditMetadata.Polling);
        e.MapPost("", async (ElevatedRequestBody body, ElevatedService s, CancellationToken ct) =>
        {
            var r = await s.RequestAsync(body, ct);
            return Results.Created($"/api/v1/audit/elevated-access/{r.Id}", r);
        }).WithName("RequestElevatedAccess");
        e.MapPost("/{id:guid}/approve", async (Guid id, ElevatedDecisionBody? body, ElevatedService s, CancellationToken ct) => Results.Ok(await s.ApproveAsync(id, body, ct)))
            .WithName("ApproveElevatedAccess");
        e.MapPost("/{id:guid}/reject", async (Guid id, ElevatedDecisionBody? body, ElevatedService s, CancellationToken ct) => Results.Ok(await s.RejectAsync(id, body, ct)))
            .WithName("RejectElevatedAccess");
        e.MapPost("/{id:guid}/revoke", async (Guid id, ElevatedService s, CancellationToken ct) => Results.Ok(await s.RevokeAsync(id, ct))).WithName("RevokeElevatedAccess");
        // Development only: run the expiry sweep now (demo "advance the dev clock").
        e.MapPost("/dev/expire", async (AudAccess access, ElevatedService s, IHostEnvironment env, CancellationToken ct) =>
        {
            if (!env.IsDevelopment() || !access.CanApproveElevated) throw new NotFoundException();
            return Results.Ok(new { expired = await s.ExpireAsync(ct) });
        }).WithName("ExpireElevatedAccessNow");

        // ── Evidence packs ───────────────────────────────────────────────────────────────────────────────────────────
        var ev = app.MapGroup("/api/v1/evidence").WithTags("evidence").RequireUser();
        ev.MapPost("/packs", async (PackRequestBody body, EvidenceService s, CancellationToken ct) =>
        {
            var r = await s.QueueAsync(body, ct);
            return Results.Accepted($"/api/v1/evidence/packs/{r.Id}", r);
        }).WithName("RequestEvidencePack");
        ev.MapGet("/packs", async (bool? mine, string? cursor, EvidenceService s, CancellationToken ct) => Results.Ok(await s.ListAsync(mine ?? false, cursor, ct)))
            .WithName("ListEvidencePacks");
        ev.MapGet("/packs/{id:guid}", async (Guid id, EvidenceService s, CancellationToken ct) => Results.Ok(await s.GetAsync(id, ct))).WithName("GetEvidencePack");
        ev.MapPost("/packs/{id:guid}/retry", async (Guid id, EvidenceService s, CancellationToken ct) => Results.Accepted($"/api/v1/evidence/packs/{id}", await s.RetryAsync(id, ct)))
            .WithName("RetryEvidencePack");
        ev.MapGet("/presets", (AudAccess access) =>
        {
            access.RequirePacks();
            return Results.Ok(new { items = EvidenceService.Presets });
        }).WithName("ListEvidencePresets");
        // PRT-07: always the caller's own records (no user parameter exists).
        ev.MapPost("/personal", async (PersonalBody? body, PersonalEvidence s, CancellationToken ct) =>
            Results.Ok(await s.CreateAsync(body ?? new PersonalBody(null, null, null), ct)))
            .RequirePermission(KernelPermissions.SelfService).WithName("CreatePersonalEvidence");
        // The public signing certificate (PEM) for offline pinning with epms-verify --cert.
        ev.MapGet("/signing-certificate", async (AudAccess access, IEvidenceSigner signer, CancellationToken ct) =>
        {
            if (!access.CanPacks && !access.CanVerify) throw new ForbiddenException();
            var cert = await signer.CertificateAsync(ct);
            return Results.Text(cert.ExportCertificatePem(), "application/x-pem-file");
        }).WithName("GetEvidenceSigningCertificate");
    }
}
