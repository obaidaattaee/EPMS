using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Att.Application;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Att.Domain;
using Epms.Modules.Att.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Pub.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Epms.Modules.Att.Endpoints;

/// <summary>Attestation endpoints under /api/v1/att (M10 §6).</summary>
internal static class AttEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var att = app.MapGroup("/api/v1/att").WithTags("att").RequireUser();

        // ── Mine ──
        att.MapGet("/mine", async (string? status, AttestationService s, CancellationToken ct) =>
            Results.Ok(new { items = await s.MineListAsync(status == "history" ? "history" : "open", ct) })).WithName("GetMyAttestations");
        att.MapGet("/mine/summary", async (AttestationService s, CancellationToken ct) => Results.Ok(await s.SummaryAsync(ct))).WithName("GetMyAttestationSummary");
        att.MapGet("/mine/evidence.pdf", async (string? lang, ICurrentUser me, IUserDirectory users, EvidenceService evidence, IAuditWriter audit, IUnitOfWork uow, CancellationToken ct) =>
        {
            var language = lang == "ar" ? "ar" : "en";
            var uid = Guid.Parse(me.UserId!);
            var rows = (await evidence.RowsAsync(EvidenceScopes.User, uid.ToString(), ct)).Where(r => r.Status == AttStatuses.Completed).ToList();
            var person = await users.GetAsync(uid, ct);
            var pdf = await evidence.PdfAsync(language == "ar" ? "سجل إقراراتي" : "My acknowledgment record", person?.DisplayName(language) ?? "", rows, language, ct);
            await uow.ExecuteAsync(_ => { audit.Record("att.evidence.exported", "iam.user", uid.ToString(), null, new { scope = "self", rows = rows.Count, format = "pdf" }); return Task.CompletedTask; }, ct);
            return Results.File(pdf, "application/pdf", "my-acknowledgments.pdf");
        }).WithName("GetMyEvidencePdf");
        att.MapGet("/{id:guid}/evidence.pdf", async (Guid id, string? lang, AttDbContext db, ICurrentUser me, IPermissionService p, IUserDirectory users,
            EvidenceService evidence, IAuditWriter audit, IUnitOfWork uow, CancellationToken ct) =>
        {
            var a = await db.Attestations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("attestation_not_found");
            var orgWide = p.HasAnyScope(AttPermissions.EvidenceExport, "all") || p.HasAnyScope(AttPermissions.ViewStatus, "all");
            if (a.UserId.ToString() != me.UserId && !orgWide) throw new NotFoundException("attestation_not_found");
            var language = lang == "ar" ? "ar" : "en";
            var person = await users.GetAsync(a.UserId, ct);
            var rows = await evidence.OneAsync(id, ct);
            var pdf = await evidence.PdfAsync(language == "ar" ? "إثبات إقرار" : "Acknowledgment evidence", person?.DisplayName(language) ?? "", rows, language, ct);
            await uow.ExecuteAsync(_ => { audit.Record("att.evidence.exported", "att.attestation", id.ToString(), null, new { scope = "attestation", format = "pdf" }); return Task.CompletedTask; }, ct);
            return Results.File(pdf, "application/pdf", $"acknowledgment-{rows.FirstOrDefault()?.DocumentCode ?? "record"}.pdf");
        }).WithName("GetAttestationEvidencePdf");
        att.MapGet("/documents/{docId:guid}/my", async (Guid docId, AttestationService s, CancellationToken ct) =>
            await s.PanelAsync(docId, ct) is { } panel ? Results.Ok(panel) : Results.NoContent()).WithName("GetMyDocumentAttestation");
        att.MapPost("/{id:guid}/open", async (Guid id, AttestationService s, CancellationToken ct) => Results.Ok(await s.OpenAsync(id, ct))).WithName("OpenAttestation");
        att.MapPost("/{id:guid}/progress", async (Guid id, ProgressRequest body, AttestationService s, CancellationToken ct) =>
            Results.Ok(await s.ProgressAsync(id, body, ct))).WithName("ReportAttestationProgress");
        att.MapPost("/{id:guid}/acknowledge", async (Guid id, AcknowledgeRequest body, HttpContext http, AttestationService s, CancellationToken ct) =>
            Results.Ok(await s.AcknowledgeAsync(id, body, http.Connection.RemoteIpAddress, http.Request.Headers.UserAgent.ToString(), ct))).WithName("AcknowledgeAttestation");
        att.MapPost("/{id:guid}/decline", async (Guid id, DeclineRequest body, AttestationService s, CancellationToken ct) =>
        {
            await s.DeclineAsync(id, body, ct);
            return Results.NoContent();
        }).WithName("DeclineAttestation");
        att.MapPost("/{id:guid}/remind", async (Guid id, AttDbContext db, ICurrentUser me, IPermissionService p, AttScope scope, IDocumentCatalogue docs,
            TeamService team, CancellationToken ct) =>
        {
            var a = await db.Attestations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("attestation_not_found");
            var d = await docs.GetAsync(a.DocumentId, ct);
            var uid = Guid.Parse(me.UserId!);
            var allowed = p.Has(AttPermissions.ManageCampaigns) || d?.OwnerId == uid || (scope.Team && (await scope.TeamAsync(ct)).Contains(a.UserId));
            if (!allowed) throw new NotFoundException("attestation_not_found");
            if (!a.IsOpen) throw new EpmsProblemException(409, "attestation_closed");
            await team.RemindOneAsync(a, ct);
            return Results.NoContent();
        }).WithName("RemindAttestation");

        // ── Team ──
        att.MapGet("/team", async (string? q, int? page, int? size, TeamService s, CancellationToken ct) =>
            Results.Ok(await s.ViewAsync(q, page ?? 1, size ?? 25, ct))).WithName("GetMyTeam");
        att.MapGet("/team/users/{userId:guid}", async (Guid userId, TeamService s, CancellationToken ct) => Results.Ok(await s.MemberAsync(userId, ct)))
            .WithName("GetTeamMember");
        att.MapPost("/team/remind", async (TeamRemindRequest body, TeamService s, CancellationToken ct) => Results.Ok(new { sent = await s.RemindAsync(body, ct) }))
            .WithName("RemindTeam");

        // ── Campaigns ──
        att.MapGet("/campaigns", async (CampaignService s, CancellationToken ct) => Results.Ok(await s.ListAsync(ct))).WithName("ListCampaigns");
        att.MapPost("/campaigns", async (CampaignCreateRequest body, CampaignService s, CancellationToken ct) =>
        {
            var card = await s.CreateAsync(body, ct);
            return Results.Created($"/api/v1/att/campaigns/{card.Id}", card);
        }).WithName("CreateCampaign");
        att.MapGet("/campaigns/eligible-documents", async (IPermissionService p, IDocumentCatalogue docs, CancellationToken ct) =>
        {
            p.Require(AttPermissions.ManageCampaigns);
            var all = await docs.GetManyAsync(await docs.ListIdsAsync(ct), ct);
            return Results.Ok(new
            {
                items = all.Where(d => d.Status == "published" && d.AttestationRequired).OrderBy(d => d.Code, StringComparer.Ordinal)
                    .Select(d => new { d.Id, d.Code, d.TitleEn, d.TitleAr, d.TypeCode, d.Classification }),
            });
        }).WithName("ListCampaignDocuments");
        // Audience picker for the New campaign modal (reuses M09's resolver; campaign managers may not hold pub.publish_retire).
        att.MapGet("/campaigns/audience/options", async (IPermissionService p, IOrgDirectory org, IUserDirectory users, CancellationToken ct) =>
        {
            p.Require(AttPermissions.ManageCampaigns);
            return Results.Ok(new
            {
                orgUnits = (await org.UnitsAsync(ct)).Where(u => u.Active).Select(u => new { u.Code, u.NameEn, u.NameAr, u.ParentCode }),
                roles = (await users.ListRolesAsync(ct)).Select(r => new { r.Id, r.NameEn, r.NameAr }),
                jobTitles = (await org.JobTitlesAsync(ct)).Where(t => t.Active).Select(t => new { t.NameEn, t.NameAr }),
                locations = (await org.LocationsAsync(ct)).Where(l => l.Active).Select(l => new { l.Id, l.NameEn, l.NameAr }),
                groups = (await org.GroupsAsync(ct)).Where(g => g.Active).Select(g => new { g.Id, g.NameEn, g.NameAr }),
                employmentTypes = UserEmploymentTypes.All,
            });
        }).WithName("GetCampaignAudienceOptions");
        att.MapPost("/campaigns/audience/preview", async (CampaignAudiencePreview body, IPermissionService p, IAudienceResolver audience, CancellationToken ct) =>
        {
            p.Require(AttPermissions.ManageCampaigns);
            return Results.Ok(await audience.CountAsync(body.Rules ?? [], "internal", ct));
        }).WithName("PreviewCampaignAudience");
        att.MapGet("/campaigns/{id:guid}", async (Guid id, int? page, int? size, CampaignService s, CancellationToken ct) =>
            Results.Ok(await s.DetailAsync(id, page ?? 1, size ?? 10, ct))).WithName("GetCampaign");
        att.MapPost("/campaigns/{id:guid}/remind", async (Guid id, CampaignService s, CancellationToken ct) => Results.Ok(new { sent = await s.RemindAsync(id, ct) }))
            .WithName("RemindCampaign");
        att.MapPost("/campaigns/{id:guid}/escalate", async (Guid id, CampaignService s, CancellationToken ct) => Results.Ok(new { sent = await s.EscalateAsync(id, ct) }))
            .WithName("EscalateCampaign");

        // ── Offline, export, disciplinary settings ──
        att.MapPost("/offline", async (OfflineRequest body, OfflineService s, CancellationToken ct) =>
            Results.Created("/api/v1/att/offline", new { id = await s.RecordAsync(body, ct) })).WithName("RecordOfflineAttestation");
        att.MapGet("/export", async (string scope, string id, string? format, string? lang, IPermissionService p, ICurrentUser me, EvidenceService evidence,
            IAuditWriter audit, IUnitOfWork uow, CancellationToken ct) =>
        {
            if (!EvidenceScopes.All.Contains(scope)) throw new EpmsProblemException(422, "scope_invalid");
            var orgWide = p.HasAnyScope(AttPermissions.EvidenceExport, "all") || p.HasAnyScope(AttPermissions.ViewStatus, "all");
            var self = scope == EvidenceScopes.User && id == me.UserId
                && (p.HasAnyScope(AttPermissions.EvidenceExport, "own") || p.HasAnyScope(AttPermissions.ViewStatus, "own"));
            if (!orgWide && !self) throw new ForbiddenException();
            var (content, name, type) = await evidence.ExportAsync(scope, id, format == "pdf" ? "pdf" : "csv", lang == "ar" ? "ar" : "en", ct);
            await uow.ExecuteAsync(_ => { audit.Record("att.evidence.exported", "att.export", $"{scope}:{id}", null, new { scope, id, format = format ?? "csv" }); return Task.CompletedTask; }, ct);
            return Results.File(content, type, name);
        }).WithName("ExportAttestationEvidence");
        att.MapGet("/disciplinary/{typeCode}", async (string typeCode, DisciplinaryService s, CancellationToken ct) => Results.Ok(await s.GetAsync(typeCode, ct)))
            .WithName("GetDisciplinarySetting");
        att.MapPut("/disciplinary/{typeCode}", async (string typeCode, DisciplinarySettingRequest body, DisciplinaryService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(typeCode, body, ct))).WithName("SaveDisciplinarySetting");

        // ── Development only: quiz pass until M11, and the sweep with a shifted clock (demo step 7) ──
        if (app.ServiceProvider.GetRequiredService<IHostEnvironment>().IsDevelopment())
        {
            att.MapPost("/{id:guid}/dev/quiz-pass", async (Guid id, int? score, AttestationService s, CancellationToken ct) =>
            {
                await s.DevQuizPassAsync(id, score ?? 100, ct);
                return Results.NoContent();
            }).WithName("DevPassQuiz").ExcludeFromDescription();
            att.MapPost("/dev/sweep", async (Guid? attestation, int? days, AttDbContext db, IUnitOfWork uow, AttSweepJob job, CancellationToken ct) =>
            {
                if (attestation is { } aid)
                {
                    var shift = Math.Clamp(days ?? 24, 1, 120);
                    await uow.ExecuteAsync(async c =>
                    {
                        var row = await db.Attestations.FirstOrDefaultAsync(x => x.Id == aid, c) ?? throw new NotFoundException("attestation_not_found");
                        if (!row.IsOpen) throw new EpmsProblemException(409, "attestation_closed");
                        row.DueAt = row.DueAt.AddDays(-shift);
                        row.AssignedAt = row.AssignedAt.AddDays(-shift);
                        await db.SaveChangesAsync(c);
                    }, ct);
                }
                return Results.Ok(await job.SweepAsync(ct, ignoreHour: true));
            }).WithName("DevRunAttSweep").ExcludeFromDescription();
        }
    }
}

internal sealed record CampaignAudiencePreview(IReadOnlyList<AudienceLine>? Rules);
