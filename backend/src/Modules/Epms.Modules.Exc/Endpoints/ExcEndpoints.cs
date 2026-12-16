using Epms.Kernel.Api;
using Epms.Kernel.Flags;
using Epms.Kernel.Security;
using Epms.Modules.Exc.Application;
using Epms.Modules.Exc.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Epms.Modules.Exc.Endpoints;

/// <summary>Exceptions under /api/v1/exceptions (M14 §6). Decisions go through M08: POST /api/v1/wf/tasks/{taskId}/decision. The
/// whole group answers 404 feature_disabled while the tenant's `exceptions` flag is off (TEN-04).</summary>
internal static class ExcEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/exceptions").WithTags("exceptions").RequireUser()
            .AddEndpointFilter(async (ctx, next) =>
            {
                await ctx.HttpContext.RequestServices.GetRequiredService<IFeatureFlags>().RequireAsync(KernelFlags.Exceptions, ctx.HttpContext.RequestAborted);
                return await next(ctx);
            });

        static ExceptionFilter F(string? status, string? risk, int? l, int? i, string? document, string? department, Guid? requester, string? q) =>
            new(status, risk, l, i, document, department, requester, q);

        g.MapGet("", async (string? status, string? risk, int? l, int? i, string? document, string? department, Guid? requester, string? q, string? cursor,
                int? limit, ExceptionQueries s, CancellationToken ct) =>
            Results.Ok(await s.RegisterAsync(F(status, risk, l, i, document, department, requester, q), cursor, limit, ct))).WithName("ListExceptions").RequireApiScope("exceptions.read");
        g.MapGet("/mine", async (ExceptionQueries s, CancellationToken ct) => Results.Ok(new { items = await s.MineAsync(ct) })).WithName("MyExceptions");
        g.MapGet("/kpis", async (ExceptionQueries s, CancellationToken ct) => Results.Ok(await s.KpisAsync(ct))).WithName("GetExceptionKpis");
        g.MapGet("/matrix", async (ExceptionQueries s, CancellationToken ct) => Results.Ok(new { cells = await s.CountByRiskCellAsync(ct) }))
            .WithName("GetExceptionMatrix");
        g.MapGet("/export", async (string? status, string? risk, int? l, int? i, string? document, string? department, Guid? requester, string? q,
            ExceptionQueries s, CancellationToken ct) =>
        {
            var (bytes, name) = await s.ExportAsync(F(status, risk, l, i, document, department, requester, q), ct);
            return Results.File(bytes, "text/csv; charset=utf-8", name);
        }).WithName("ExportExceptions");

        g.MapGet("/settings", async (SettingsService s, CancellationToken ct) => Results.Ok(await s.GetAsync(ct))).WithName("GetExceptionSettings");
        g.MapPut("/settings", async (SettingsRequest body, SettingsService s, CancellationToken ct) => Results.Ok(await s.PutAsync(body, ct)))
            .WithName("PutExceptionSettings");
        g.MapGet("/routing-rules", async (SettingsService s, CancellationToken ct) => Results.Ok(await s.RulesAsync(ct))).WithName("GetExceptionRoutingRules");
        g.MapPut("/routing-rules", async (RulesRequest body, SettingsService s, CancellationToken ct) => Results.Ok(await s.PutRulesAsync(body, ct)))
            .WithName("PutExceptionRoutingRules");
        g.MapGet("/documents/{code}/clauses", async (string code, string? lang, ClauseOptions s, CancellationToken ct) =>
                Results.Ok(new { items = await s.ListAsync(code, lang, ct) }))
            .WithName("ExceptionClauseOptions");

        g.MapGet("/{key}", async (string key, ExceptionQueries s, CancellationToken ct) => Results.Ok(await s.DetailAsync(key, ct))).WithName("GetException").RequireApiScope("exceptions.read");
        g.MapPost("", async (ExceptionRequest body, HttpContext http, ExceptionCommands s, ExceptionQueries q, CancellationToken ct) =>
        {
            // A double click must never create two requests (the idempotency middleware replays by key).
            if (string.IsNullOrWhiteSpace(http.Request.Headers["Idempotency-Key"].ToString())) throw new EpmsProblemException(400, "idempotency_key_required");
            var e = await s.CreateCoreAsync(body, ct);
            return Results.Created($"/api/v1/exceptions/{e.Code}", await q.DetailAsync(e.Code, ct));
        }).WithName("CreateException").RequireApiScope("exceptions.write");
        g.MapPatch("/{id:guid}", async (Guid id, ExceptionRequest body, ExceptionCommands s, ExceptionQueries q, CancellationToken ct) =>
            Results.Ok(await q.DetailAsync((await s.PatchAsync(id, body, ct)).Code, ct))).WithName("PatchException");
        g.MapPost("/{id:guid}/submit", async (Guid id, ExceptionCommands s, ExceptionQueries q, CancellationToken ct) =>
            Results.Ok(await q.DetailAsync((await s.SubmitAsync(id, ct)).Code, ct))).WithName("SubmitException");
        g.MapPost("/{id:guid}/renew", async (Guid id, RenewRequest body, ExceptionCommands s, ExceptionQueries q, CancellationToken ct) =>
            Results.Ok(await q.DetailAsync((await s.RenewAsync(id, body, ct)).Code, ct))).WithName("RenewException");
        g.MapPost("/{id:guid}/close", async (Guid id, ReasonRequest body, ExceptionCommands s, ExceptionQueries q, CancellationToken ct) =>
            Results.Ok(await q.DetailAsync((await s.CloseAsync(id, body, ct)).Code, ct))).WithName("CloseException");
        g.MapPost("/{id:guid}/revoke", async (Guid id, ReasonRequest body, ExceptionCommands s, ExceptionQueries q, CancellationToken ct) =>
            Results.Ok(await q.DetailAsync((await s.RevokeAsync(id, body, ct)).Code, ct))).WithName("RevokeException");

        // Supporting evidence (SDC-12: kernel upload, scanned clean, owner module `exc`).
        g.MapPost("/{id:guid}/attachments", async (Guid id, AttachRequest body, ExceptionAttachments s, CancellationToken ct) =>
            Results.Ok(await s.AddAsync(id, body, ct))).WithName("AddExceptionAttachment");
        g.MapDelete("/{id:guid}/attachments/{fileId:guid}", async (Guid id, Guid fileId, ExceptionAttachments s, CancellationToken ct) =>
        {
            await s.RemoveAsync(id, fileId, ct);
            return Results.NoContent();
        }).WithName("RemoveExceptionAttachment");
        g.MapGet("/{key}/attachments/{fileId:guid}", async (string key, Guid fileId, ExceptionAttachments s, CancellationToken ct) =>
        {
            var (content, name, type) = await s.OpenAsync(key, fileId, ct);
            return Results.File(content, type, name);
        }).WithName("DownloadExceptionAttachment");

        // Development only: run the expiry sweep as of a date (demo "dev clock").
        g.MapPost("/dev/sweep", async (DateOnly? asOf, ExcAccess access, ExpirySweep s, IHostEnvironment env, CancellationToken ct) =>
        {
            if (!env.IsDevelopment() || !access.CanManage) throw new ForbiddenException();
            return Results.Ok(await s.RunAsync(asOf, ct));
        }).WithName("RunExceptionSweep");
    }
}
