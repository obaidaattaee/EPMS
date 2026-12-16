using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Modules.Rpt.Application;
using Epms.Modules.Rpt.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;

namespace Epms.Modules.Rpt.Endpoints;

/// <summary>
/// Reporting under /api/v1/reports (M17 §6). Every read accepts period=30d|qtr|ytd|custom (&amp;from=&amp;to=) and scope=org|team|own, validated
/// against the caller's rpt.view grants (403 scope_not_allowed). Exports are async (202 + job id) and audited.
/// </summary>
internal static class RptEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/reports").WithTags("reports").RequireUser();

        // ── Dashboard (rpt.view all / team / own_docs) ────────────────────────────────────────────────────────────────
        var d = g.MapGroup("/dashboard");
        async Task<(ReportScope, Domain.ReportPeriod)> Ctx(RptAccess a, ScopeResolver r, Periods p, string? scope, string? period, DateOnly? from, DateOnly? to, CancellationToken ct)
        {
            a.RequireDashboard();
            return (await r.ResolveAsync(scope, RptAccess.DashboardScopes, ct), p.Resolve(period, from, to));
        }
        d.MapGet("/summary", async (string? scope, string? period, DateOnly? from, DateOnly? to, RptAccess a, ScopeResolver r, Periods p, DashboardQueries q, CancellationToken ct) =>
        {
            var (s, per) = await Ctx(a, r, p, scope, period, from, to, ct);
            return Results.Ok(await q.SummaryAsync(s, per, ct));
        }).WithName("GetDashboardSummary");
        d.MapGet("/trend", async (string? scope, string? period, DateOnly? from, DateOnly? to, RptAccess a, ScopeResolver r, Periods p, DashboardQueries q, CancellationToken ct) =>
        {
            var (s, per) = await Ctx(a, r, p, scope, period, from, to, ct);
            return Results.Ok(await q.TrendAsync(s, per, ct));
        }).WithName("GetDashboardTrend");
        d.MapGet("/status-mix", async (string? scope, string? period, DateOnly? from, DateOnly? to, RptAccess a, ScopeResolver r, Periods p, DashboardQueries q, CancellationToken ct) =>
        {
            var (s, per) = await Ctx(a, r, p, scope, period, from, to, ct);
            return Results.Ok(new { items = await q.StatusMixAsync(s, per, ct) });
        }).WithName("GetDashboardStatusMix");
        d.MapGet("/departments", async (string? scope, string? period, DateOnly? from, DateOnly? to, RptAccess a, ScopeResolver r, Periods p, DashboardQueries q, CancellationToken ct) =>
        {
            var (s, per) = await Ctx(a, r, p, scope, period, from, to, ct);
            return Results.Ok(new { byPerson = s.Kind == ReportScopes.Team, items = await q.DepartmentsAsync(s, per, ct) });
        }).WithName("GetDashboardDepartments");
        d.MapGet("/document-rates", async (string? ids, string? scope, RptAccess a, ScopeResolver r, Periods p, DashboardQueries q, CancellationToken ct) =>
        {
            var (s, per) = await Ctx(a, r, p, scope, null, null, null, ct);
            var list = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().Take(200).ToList();
            return Results.Ok(new { items = await q.DocumentRatesAsync(s, per, list, ct) });
        }).WithName("GetDashboardDocumentRates");
        d.MapGet("/frameworks", async (string? scope, string? period, RptAccess a, ScopeResolver r, Periods p, DashboardQueries q, CancellationToken ct) =>
        {
            var (s, _) = await Ctx(a, r, p, scope, period, null, null, ct);
            return Results.Ok(new { items = await q.FrameworksAsync(s.Language, ct) });
        }).WithName("GetDashboardFrameworks");
        d.MapGet("/pipeline", async (string? scope, string? period, DateOnly? from, DateOnly? to, RptAccess a, ScopeResolver r, Periods p, DashboardQueries q, CancellationToken ct) =>
        {
            var (s, per) = await Ctx(a, r, p, scope, period, from, to, ct);
            return Results.Ok(await q.PipelineAsync(s, per, ct));
        }).WithName("GetDashboardPipeline");
        d.MapGet("/risk-matrix", async (string? scope, string? period, RptAccess a, ScopeResolver r, Periods p, DashboardQueries q, CancellationToken ct) =>
        {
            await Ctx(a, r, p, scope, period, null, null, ct);
            return Results.Ok(await q.RiskMatrixAsync(ct));
        }).WithName("GetDashboardRiskMatrix");
        d.MapGet("/activity", async (string? scope, string? period, string? cursor, RptAccess a, ScopeResolver r, Periods p, DashboardQueries q, CancellationToken ct) =>
        {
            var (s, per) = await Ctx(a, r, p, scope, period, null, null, ct);
            return Results.Ok(await q.ActivityAsync(s, per, cursor, ct));
        }).WithName("GetDashboardActivity");
        d.MapGet("/attention", async (string? scope, string? period, RptAccess a, ScopeResolver r, Periods p, DashboardQueries q, CancellationToken ct) =>
        {
            var (s, per) = await Ctx(a, r, p, scope, period, null, null, ct);
            return Results.Ok(new { items = await q.AttentionAsync(s, per, ct) });
        }).WithName("GetDashboardAttention");
        d.MapGet("/drill", async (string widget, string key, int? page, string? scope, string? period, DateOnly? from, DateOnly? to, RptAccess a, ScopeResolver r, Periods p,
            AnalyticsQueries q, CancellationToken ct) =>
        {
            var (s, per) = await Ctx(a, r, p, scope, period, from, to, ct);
            return Results.Ok(await q.DrillAsync("dashboard", widget, key, page ?? 1, s, per, ct));
        }).WithName("DrillDashboard");
        d.MapPost("/remind", async (string? scope, string? period, RptAccess a, ScopeResolver r, Periods p, AttentionReminder rem, CancellationToken ct) =>
        {
            if (!a.CanRemind) throw new ForbiddenException();
            var (s, per) = await Ctx(a, r, p, scope, period, null, null, ct);
            return Results.Ok(await rem.RemindAsync(s, per, ct));
        }).WithName("RemindAttentionOwners");

        // ── Analytics (rpt.view all) ──────────────────────────────────────────────────────────────────────────────────
        g.MapGet("/analytics/{section}", async (string section, string? period, DateOnly? from, DateOnly? to, RptAccess a, ScopeResolver r, Periods p, AnalyticsQueries q,
            CancellationToken ct) =>
        {
            a.RequireAnalytics();
            if (!AnalyticsQueries.Sections.Contains(section)) throw new NotFoundException("section_not_found");
            var s = await r.ResolveAsync(ReportScopes.Org, [ReportScopes.Org], ct);
            return Results.Ok(await q.SectionAsync(section, s, p.Resolve(period, from, to), ct));
        }).WithName("GetAnalyticsSection");
        g.MapGet("/analytics/{section}/drill", async (string section, string? widget, string? key, int? page, string? period, DateOnly? from, DateOnly? to, RptAccess a,
            ScopeResolver r, Periods p, AnalyticsQueries q, CancellationToken ct) =>
        {
            a.RequireAnalytics();
            if (section == "violations" || !AnalyticsQueries.Sections.Contains(section)) throw new NotFoundException("drill_unavailable");
            if (string.IsNullOrEmpty(widget) || key is null) throw new EpmsProblemException(400, "drill_key_invalid");
            var s = await r.ResolveAsync(ReportScopes.Org, [ReportScopes.Org], ct);
            return Results.Ok(await q.DrillAsync(section, widget, key, page ?? 1, s, p.Resolve(period, from, to), ct));
        }).WithName("DrillAnalytics");

        // ── Exports (view permission of the target; async, audited) ──────────────────────────────────────────────────
        g.MapPost("/exports", async (ExportRequest body, ExportService s, CancellationToken ct) =>
        {
            var job = await s.RequestAsync(body, ct);
            return Results.Accepted($"/api/v1/reports/exports/{job.Id}", job);
        }).WithName("RequestReportExport");
        g.MapGet("/exports/{id:guid}", async (Guid id, ExportService s, CancellationToken ct) => Results.Ok(await s.GetAsync(id, ct))).WithName("GetReportExport");
        g.MapGet("/exports/{id:guid}/file", async (Guid id, ExportService s, CancellationToken ct) =>
        {
            var (content, name, type) = await s.OpenAsync(id, ct);
            return Results.File(content, type, name);
        }).WithName("DownloadReportExport");

        // ── Saved reports and the dataset registry ───────────────────────────────────────────────────────────────────
        g.MapGet("/saved", async (SavedReports s, CancellationToken ct) => Results.Ok(new { items = await s.ListAsync(ct) })).WithName("ListSavedReports");
        g.MapGet("/saved/{id:guid}", async (Guid id, SavedReports s, CancellationToken ct) => Results.Ok(await s.GetAsync(id, ct))).WithName("GetSavedReport");
        g.MapPost("/saved", async (SavedReportRequest body, SavedReports s, CancellationToken ct) =>
        {
            var r = await s.CreateAsync(body, ct);
            return Results.Created($"/api/v1/reports/saved/{r.Id}", r);
        }).WithName("CreateSavedReport");
        g.MapPut("/saved/{id:guid}", async (Guid id, SavedReportRequest body, SavedReports s, CancellationToken ct) => Results.Ok(await s.UpdateAsync(id, body, ct)))
            .WithName("UpdateSavedReport");
        g.MapDelete("/saved/{id:guid}", async (Guid id, SavedReports s, CancellationToken ct) => { await s.DeleteAsync(id, ct); return Results.NoContent(); })
            .WithName("DeleteSavedReport");
        g.MapGet("/saved/{id:guid}/run", async (Guid id, string? scope, RptAccess a, ScopeResolver r, SavedReports s, CancellationToken ct) =>
        {
            a.RequireAnalytics();
            return Results.Ok(await s.RunAsync(id, await r.ResolveAsync(scope, RptAccess.DatasetScopes, ct), ct));
        }).WithName("RunSavedReport");
        g.MapPost("/preview", async (SavedReportRequest body, SavedReports s, CancellationToken ct) => Results.Ok(await s.PreviewAsync(body, ct))).WithName("PreviewReport");
        g.MapGet("/datasets", async (RptAccess a, DatasetRegistry reg, CancellationToken ct) =>
        {
            if (!a.CanBuild) throw new ForbiddenException();
            return Results.Ok(new { items = await reg.AvailableAsync(ct) });
        }).WithName("ListReportDatasets").RequireApiScope("reports.read");

        // ── Schedules (rpt.schedule) ─────────────────────────────────────────────────────────────────────────────────
        g.MapGet("/schedules", async (Schedules s, CancellationToken ct) => Results.Ok(new { items = await s.ListAsync(ct) })).WithName("ListReportSchedules");
        g.MapPost("/schedules", async (ScheduleRequest body, Schedules s, CancellationToken ct) =>
        {
            var r = await s.CreateAsync(body, ct);
            return Results.Created($"/api/v1/reports/schedules/{r.Id}", r);
        }).WithName("CreateReportSchedule");
        g.MapPut("/schedules/{id:guid}", async (Guid id, ScheduleRequest body, Schedules s, CancellationToken ct) => Results.Ok(await s.UpdateAsync(id, body, ct)))
            .WithName("UpdateReportSchedule");
        g.MapDelete("/schedules/{id:guid}", async (Guid id, Schedules s, CancellationToken ct) => { await s.DeleteAsync(id, ct); return Results.NoContent(); })
            .WithName("DeleteReportSchedule");
        g.MapGet("/recipients", async (string? q, Guid? reportId, string? section, Schedules s, CancellationToken ct) =>
            Results.Ok(new { items = await s.RecipientsAsync(q, reportId, section, ct) })).WithName("ListReportRecipients");
        // Development only: run one schedule now (demo "dev clock").
        g.MapPost("/schedules/{id:guid}/run-now", async (Guid id, RptAccess a, ScheduleRunner runner, IHostEnvironment env, Epms.Kernel.Time.IClock clock, CancellationToken ct) =>
        {
            if (!env.IsDevelopment() || !a.CanSchedule) throw new ForbiddenException();
            return Results.Ok(await runner.RunAsync(id, "manual-" + clock.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture), false, ct));
        }).WithName("RunReportScheduleNow");

        // ── Settings ─────────────────────────────────────────────────────────────────────────────────────────────────
        g.MapGet("/settings/index-weights", async (WeightsService s, CancellationToken ct) => Results.Ok(await s.GetAsync(ct))).WithName("GetIndexWeights");
        g.MapPut("/settings/index-weights", async (WeightsDto body, WeightsService s, CancellationToken ct) => Results.Ok(await s.PutAsync(body, ct))).WithName("PutIndexWeights");

        // Development only: rebuild the projections (rpt.projection-catchup runs as a job in production).
        g.MapPost("/dev/catch-up", async (RptAccess a, Projector p, Epms.Kernel.Data.IUnitOfWork uow, IHostEnvironment env, CancellationToken ct) =>
        {
            if (!env.IsDevelopment() || !a.CanConfigureWeights) throw new ForbiddenException();
            await uow.ExecuteAsync(c => p.CatchUpAsync(c), ct);
            return Results.NoContent();
        }).WithName("RunReportingCatchUp");
    }
}
