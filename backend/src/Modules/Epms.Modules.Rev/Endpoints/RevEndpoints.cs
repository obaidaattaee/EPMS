using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Security;
using Epms.Modules.Rev.Application;
using Epms.Modules.Rev.Domain;
using Epms.Modules.Rev.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Epms.Modules.Rev.Endpoints;

/// <summary>Reviews, legal holds and the retention log under /api/v1/reviews (M13 §6).</summary>
internal static class RevEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var rev = app.MapGroup("/api/v1/reviews").WithTags("reviews").RequireUser();

        rev.MapGet("", async (int? due_within, bool? overdue, Guid? owner, string? department, DateOnly? date, string? q, string? cursor, int? limit,
                ReviewService s, CancellationToken ct) =>
            Results.Ok(await s.ListAsync(new ReviewListQuery(due_within, overdue ?? false, owner, department, date, q, cursor, limit), ct)))
            .WithName("ListReviews");
        rev.MapGet("/kpis", async (ReviewService s, CancellationToken ct) => Results.Ok(await s.KpisAsync(ct))).WithName("GetReviewKpis");
        rev.MapGet("/calendar", async (DateOnly? from, DateOnly? to, ReviewService s, CancellationToken ct) =>
            Results.Ok(new { items = await s.CalendarAsync(from, to, ct) })).WithName("GetReviewCalendar");
        rev.MapGet("/documents/{documentId:guid}", async (Guid documentId, ReviewService s, CancellationToken ct) =>
            Results.Ok(await s.DocumentAsync(documentId, ct))).WithName("GetDocumentReview");
        rev.MapPut("/documents/{documentId:guid}/schedule", async (Guid documentId, ScheduleRequest body, ReviewService s, CancellationToken ct) =>
            Results.Ok(await s.SetScheduleAsync(documentId, body, ct))).WithName("SetReviewSchedule");
        rev.MapPost("/cycles/{cycleId:guid}/outcome", async (Guid cycleId, OutcomeRequest body, HttpContext http, ReviewService s, CancellationToken ct) =>
        {
            // REV-03: a double click or a retry from the e-mail link must never store two outcomes (the middleware replays by key).
            if (string.IsNullOrWhiteSpace(http.Request.Headers["Idempotency-Key"].ToString())) throw new EpmsProblemException(400, "idempotency_key_required");
            return Results.Ok(await s.RecordOutcomeAsync(cycleId, body, ct));
        }).WithName("RecordReviewOutcome");
        rev.MapPost("/cycles/{cycleId:guid}/undo-retire", async (Guid cycleId, ReviewService s, CancellationToken ct) =>
            Results.Ok(await s.UndoRetireAsync(cycleId, ct))).WithName("UndoReviewRetire");
        rev.MapPost("/remind", async (RemindRequest body, ReviewService s, CancellationToken ct) =>
            Results.Accepted(value: await s.RemindAsync(body, ct))).WithName("RemindReviewOwners");

        rev.MapGet("/legal-holds", async (string? status, RetentionService s, CancellationToken ct) => Results.Ok(await s.HoldsAsync(status, ct)))
            .WithName("ListLegalHolds");
        rev.MapPost("/legal-holds", async (PlaceHoldRequest body, RetentionService s, CancellationToken ct) => Results.Ok(await s.PlaceAsync(body, ct)))
            .WithName("PlaceLegalHold");
        rev.MapPost("/legal-holds/{id:guid}/release", async (Guid id, ReleaseHoldRequest body, RetentionService s, CancellationToken ct) =>
            Results.Ok(await s.ReleaseAsync(id, body, ct))).WithName("ReleaseLegalHold");
        rev.MapGet("/retention/actions", async (string? document, RetentionService s, CancellationToken ct) =>
            Results.Ok(new { items = await s.ActionsAsync(document, ct) })).WithName("ListRetentionActions");
        // DoD: the dry run previews exactly what the nightly job would do, without changing data.
        rev.MapPost("/retention/run", async (bool? dryRun, RevAccess access, RetentionService s, IHostEnvironment env, CancellationToken ct) =>
        {
            if (!access.CanHold) throw new EpmsProblemException(403, "forbidden");
            var dry = dryRun ?? true;
            if (!dry && !env.IsDevelopment()) throw new EpmsProblemException(403, "forbidden");
            return Results.Ok(await s.RunAsync(dry, ct));
        }).WithName("RunRetention");

        // ── Development only: the sweeps with a moved due date (demo step 4) ──
        if (app.ServiceProvider.GetRequiredService<IHostEnvironment>().IsDevelopment())
        {
            rev.MapPost("/dev/sweep", async (Guid? cycle, int? days, RevDbContext db, IUnitOfWork uow, SweepService sweep, CancellationToken ct) =>
            {
                if (cycle is { } id)
                {
                    var shift = Math.Clamp(days ?? 1, 1, 400);
                    await uow.ExecuteAsync(async c =>
                    {
                        var row = await db.Cycles.FirstOrDefaultAsync(x => x.Id == id && x.Status == CycleStatuses.Open, c) ?? throw new NotFoundException("review_cycle_not_found");
                        row.DueDate = row.DueDate.AddDays(-shift); row.Version++;
                        var s = await db.Schedules.FirstAsync(x => x.DocumentId == row.DocumentId, c);
                        s.NextReviewDate = row.DueDate; s.AnchorDate = s.NextReviewDate.AddMonths(-s.FrequencyMonths);
                        await db.SaveChangesAsync(c);
                    }, ct);
                }
                // Without a cycle, `days` runs the sweep as of that many days ahead (the load check's "next day").
                var ahead = cycle is null ? Math.Clamp(days ?? 0, 0, 400) : 0;
                return Results.Ok(await sweep.RunAsync(reminders: true, escalations: true, ct, shiftDays: ahead, ignoreHour: true));
            }).WithName("DevRunReviewSweep").ExcludeFromDescription();
            rev.MapPost("/dev/watchdog", async (OwnershipService s, CancellationToken ct) => Results.Ok(await s.WatchdogAsync(ct)))
                .WithName("DevRunOwnershipWatchdog").ExcludeFromDescription();
        }
    }
}
