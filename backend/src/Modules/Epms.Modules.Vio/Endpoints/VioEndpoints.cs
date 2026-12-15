using Epms.Kernel.Api;
using Epms.Kernel.Files;
using Epms.Kernel.Security;
using Epms.Kernel.Flags;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Vio.Application;
using Epms.Modules.Vio.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Vio.Endpoints;

public sealed record ReportBody(bool Anonymous, Guid? CategoryId, Guid? DocumentId, string? DocumentCode, string? Description, IReadOnlyList<Guid>? EvidenceFileIds);

internal static class VioEndpoints
{
    public const string Api = "/api/v1/violations", Public = "/api/v1/public/speak-up";

    public static void Map(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup(Api).WithTags("violations").RequireUser()
            .AddEndpointFilter(async (ctx, next) =>
            {
                await ctx.HttpContext.RequestServices.GetRequiredService<IFeatureFlags>().RequireAsync(VioFlags.Violations, ctx.HttpContext.RequestAborted);
                return await next(ctx);
            });

        // ── Reporting (VIO-01): every role with vio.report ──
        g.MapGet("/categories", async (VioAccess a, ReportService s, bool? all, CancellationToken ct) =>
        {
            if (!(a.CanReport || a.CanManage || a.CanConfigure)) a.RequireReport();
            return Results.Ok(new { items = await s.CategoriesAsync(a.Language, all == true && a.CanConfigure, ct), anonymousEnabled = await s.AnonymousEnabledAsync(ct) });
        });
        g.MapGet("/documents", async (VioAccess a, ReportService s, CancellationToken ct) =>
        {
            a.RequireReport();
            return Results.Ok(new { items = await s.DocumentsAsync(a.Language, ct) });
        });
        g.MapPost("/reports", async (ReportBody b, VioAccess a, ReportService s, CancellationToken ct) =>
        {
            a.RequireReport();
            // Anonymous: the signed-in identity isn't even read (M16 §5 "not linked").
            var receipt = await s.SubmitAsync(new ReportInput(b.Anonymous, b.CategoryId, b.DocumentId, b.DocumentCode, b.Description, b.EvidenceFileIds),
                b.Anonymous ? null : a.Me, ct);
            return Results.Json(receipt, statusCode: 201);
        });
        g.MapGet("/my-reports", async (VioAccess a, ReportService s, CancellationToken ct) =>
        {
            a.RequireReport();
            return Results.Ok(new { items = await s.MyReportsAsync(a.Me, ct) });
        });
        g.MapPost("/uploads", async (UploadBegin b, VioAccess a, ReportService s, CancellationToken ct) =>
        {
            var team = b.Purpose == "team";
            if (team) a.RequireManage(); else if (!a.CanManage) a.RequireReport();
            return Results.Ok(await s.BeginUploadAsync(b, Api + "/uploads", ct, team));
        });
        g.MapPost("/uploads/{id:guid}/complete", async (Guid id, VioAccess a, ReportService s, CancellationToken ct) =>
        {
            if (!a.CanManage) a.RequireReport();
            await s.CompleteUploadAsync(id, ct);
            return Results.Accepted();
        });
        g.MapGet("/uploads/{id:guid}", async (Guid id, VioAccess a, ReportService s, CancellationToken ct) =>
        {
            if (!a.CanManage) a.RequireReport();
            return Results.Ok(await s.UploadStateAsync(id, ct));
        });

        // ── Case workspace (VIO-03): vio.manage_cases + case-team membership (in the database) ──
        g.MapGet("/cases", async (string? status, Guid? category, Guid? investigator, bool? anonymous, string? q, CaseService s, CancellationToken ct) =>
            Results.Ok(new { items = await s.ListAsync(new CaseFilter(status, category, investigator, anonymous, q), ct) }));
        g.MapGet("/cases/kpis", async (CaseService s, CancellationToken ct) => Results.Ok(await s.KpisAsync(ct)));
        g.MapGet("/cases/count", async (CaseService s, CancellationToken ct) => Results.Ok(new { count = await s.NewCountAsync(ct) }));
        g.MapGet("/cases/{reference}", async (string reference, CaseService s, CancellationToken ct) => Results.Ok(await s.GetAsync(reference, ct)));
        g.MapPost("/cases/{reference}/status", async (string reference, StatusChange b, CaseService s, CancellationToken ct) =>
        {
            await s.ChangeStatusAsync(reference, b, ct);
            return Results.NoContent();
        });
        g.MapPatch("/cases/{reference}", async (string reference, CasePatch b, CaseService s, CancellationToken ct) =>
        {
            await s.PatchAsync(reference, b, ct);
            return Results.NoContent();
        });
        g.MapPost("/cases/{reference}/members", async (string reference, MemberAdd b, CaseService s, CancellationToken ct) =>
        {
            await s.AddMemberAsync(reference, b, ct);
            return Results.NoContent();
        });
        g.MapDelete("/cases/{reference}/members/{userId:guid}", async (string reference, Guid userId, CaseService s, CancellationToken ct) =>
        {
            await s.RemoveMemberAsync(reference, userId, ct);
            return Results.NoContent();
        });
        g.MapPost("/cases/{reference}/messages", async (string reference, TextBody b, CaseService s, CancellationToken ct) =>
        {
            await s.MessageAsync(reference, b, ct);
            return Results.NoContent();
        });
        g.MapPost("/cases/{reference}/notes", async (string reference, TextBody b, CaseService s, CancellationToken ct) =>
        {
            await s.NoteAsync(reference, b, ct);
            return Results.NoContent();
        });
        g.MapPost("/cases/{reference}/evidence", async (string reference, EvidenceAdd b, CaseService s, CancellationToken ct) =>
        {
            await s.AddEvidenceAsync(reference, b, ct);
            return Results.NoContent();
        });
        g.MapGet("/cases/{reference}/evidence/{evidenceId:guid}", async (string reference, Guid evidenceId, CaseService s, CancellationToken ct) =>
            Results.Ok(new { url = await s.EvidenceLinkAsync(reference, evidenceId, ct) }));
        g.MapPost("/cases/{reference}/export-itsm", async (string reference, CaseService s, CancellationToken ct) =>
        {
            await s.ExportItsmAsync(reference, ct);
            return Results.NoContent();
        });

        // ── Settings (vio.configure) ──
        g.MapGet("/settings", async (SettingsService s, CancellationToken ct) => Results.Ok(await s.GetAsync(ct)));
        g.MapPut("/settings", async (SettingsUpdate b, SettingsService s, CancellationToken ct) => Results.Ok(await s.UpdateAsync(b, ct)));
        g.MapPost("/categories", async (CategoryUpsert b, SettingsService s, CancellationToken ct) => Results.Json(await s.CreateCategoryAsync(b, ct), statusCode: 201));
        g.MapPut("/categories/{id:guid}", async (Guid id, CategoryUpsert b, SettingsService s, CancellationToken ct) => Results.Ok(await s.UpdateCategoryAsync(id, b, ct)));
        g.MapGet("/investigators", async (SettingsService s, CancellationToken ct) => Results.Ok(new { items = await s.InvestigatorsAsync(ct) }));

        // ── Anonymised trends (VIO-04) for report viewers (M17 builds the charts) ──
        g.MapGet("/stats", async (int? months, IPermissionService p, IViolationStats stats, IClock clock, CancellationToken ct) =>
        {
            p.Require("rpt.view");
            var period = StatsPeriod.LastMonths(clock.UtcNow, Math.Clamp(months ?? 12, 1, 36));
            return Results.Ok(new
            {
                byCategory = await stats.ByCategoryAsync(period, ct), byMonth = await stats.ByMonthAsync(period, ct),
                byDocument = await stats.ByDocumentAsync(period, ct), outcomes = await stats.OutcomeRatesAsync(period, ct),
            });
        });

        // Signed upload target for report evidence (private path: no IP, no user agent; authorised by the signature).
        app.MapPut(Api + "/uploads/{id:guid}/content", UploadContent).AllowAnonymous().DisableAntiforgery().WithTags("violations");

        MapPublic(app);
    }

    private static async Task<IResult> UploadContent(Guid id, long exp, string? sig, HttpRequest req, UrlSigner signer, ITenantContext tenant, IFileService files,
        PrivacyScope privacy, IFeatureFlags flags, CancellationToken ct)
    {
        if (!await flags.IsEnabledAsync(VioFlags.Violations, ct)) throw new NotFoundException();
        privacy.MakeAnonymous();
        if (signer.Validate("upload", tenant.TenantId, id, exp, sig) is { } err) throw new EpmsProblemException(403, err);
        if (await files.GetAsync(id, ct) is not { OwnerRef: null } f || !VioUploads.IsChannel(f.OwnerModule)) throw new NotFoundException();
        await files.ReceiveAsync(id, req.Body, ct);
        return Results.NoContent();
    }

    /// <summary>The public speak-up channel: no sign-in, identity dropped at the door, a neutral 404 when the module is off.</summary>
    private static void MapPublic(IEndpointRouteBuilder app)
    {
        var p = app.MapGroup(Public).WithTags("speak-up").AllowAnonymous()
            .AddEndpointFilter(async (ctx, next) =>
            {
                var sp = ctx.HttpContext.RequestServices;
                sp.GetRequiredService<PrivacyScope>().MakeAnonymous();
                if (!sp.GetRequiredService<ITenantContext>().HasTenant || !await sp.GetRequiredService<IFeatureFlags>().IsEnabledAsync(VioFlags.Violations, ctx.HttpContext.RequestAborted))
                    throw new NotFoundException();
                return await next(ctx);
            });

        p.MapGet("/info", async (FollowUpService s, CancellationToken ct) => Results.Ok(await s.InfoAsync(ct)));
        p.MapGet("/categories", async (HttpContext http, ReportService s, CancellationToken ct) =>
            Results.Ok(new { items = await s.CategoriesAsync(Lang(http), false, ct), anonymousEnabled = await s.AnonymousEnabledAsync(ct) }));
        p.MapGet("/documents", async (HttpContext http, ReportService s, CancellationToken ct) =>
            Results.Ok(new { items = await s.DocumentsAsync(Lang(http), ct) }));
        p.MapPost("/reports", async (ReportBody b, ReportService s, CancellationToken ct) =>
            Results.Json(await s.SubmitAsync(new ReportInput(true, b.CategoryId, b.DocumentId, b.DocumentCode, b.Description, b.EvidenceFileIds), null, ct), statusCode: 201));
        p.MapPost("/session", async (KeyBody b, HttpContext http, FollowUpService s, CancellationToken ct) =>
        {
            await s.OpenAsync(http, b, ct);
            return Results.NoContent();
        });
        p.MapDelete("/session", (HttpContext http, SpeakUpSession session) =>
        {
            session.End(http);
            return Results.NoContent();
        });
        p.MapGet("/case", async (HttpContext http, FollowUpService s, CancellationToken ct) => Results.Ok(await s.CaseAsync(http, ct)));
        p.MapPost("/case/messages", async (TextBody b, HttpContext http, FollowUpService s, CancellationToken ct) =>
        {
            await s.MessageAsync(http, b, ct);
            return Results.NoContent();
        });
        p.MapPost("/case/evidence", async (EvidenceAdd b, HttpContext http, FollowUpService s, CancellationToken ct) =>
        {
            await s.EvidenceAsync(http, b, ct);
            return Results.NoContent();
        });
        p.MapPost("/uploads", async (UploadBegin b, ReportService s, CancellationToken ct) => Results.Ok(await s.BeginUploadAsync(b, Public + "/uploads", ct)));
        p.MapPut("/uploads/{id:guid}/content", UploadContent).DisableAntiforgery();
        p.MapPost("/uploads/{id:guid}/complete", async (Guid id, ReportService s, CancellationToken ct) =>
        {
            await s.CompleteUploadAsync(id, ct);
            return Results.Accepted();
        });
        p.MapGet("/uploads/{id:guid}", async (Guid id, ReportService s, CancellationToken ct) => Results.Ok(await s.UploadStateAsync(id, ct)));
    }

    private static string Lang(HttpContext http) => RequestLanguage.Of(http) == "ar" ? "ar" : "en";
}
