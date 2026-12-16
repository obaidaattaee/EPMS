using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Modules.Cmp.Application;
using Epms.Modules.Cmp.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Epms.Modules.Cmp.Endpoints;

/// <summary>Frameworks, coverage and mapping (M15 §6) under /api/v1/frameworks, /controls, /mappings, /coverage and /mapping-suggestions.</summary>
internal static class CmpEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var fw = app.MapGroup("/api/v1/frameworks").WithTags("frameworks").RequireUser();
        fw.MapGet("", async (FrameworkService s, CancellationToken ct) => Results.Ok(await s.ListForUserAsync(ct))).WithName("ListFrameworks").RequireApiScope("frameworks.read");
        fw.MapPost("", async (FrameworkRequest body, FrameworkService s, CancellationToken ct) =>
        {
            var f = await s.CreateAsync(body, ct);
            return Results.Created($"/api/v1/frameworks/{f.Id}", f);
        }).WithName("CreateFramework");
        fw.MapGet("/import-template.xlsx", (string? lang, CmpAccess access) =>
        {
            access.RequireManage();
            var l = lang == "ar" ? "ar" : "en";
            return Results.File(ImportService.Template(l), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"framework-template-{l}.xlsx");
        }).WithName("GetFrameworkImportTemplate");
        fw.MapPost("/imports", async (StartImportRequest body, ImportService s, CancellationToken ct) => Results.Ok(await s.StartAsync(body, ct))).WithName("StartFrameworkImport");
        fw.MapGet("/imports/{job:guid}", async (Guid job, ImportService s, CancellationToken ct) => Results.Ok(await s.GetAsync(job, ct))).WithName("GetFrameworkImport");
        fw.MapPut("/imports/{job:guid}/columns", async (Guid job, Dictionary<string, string?> body, ImportService s, CancellationToken ct) =>
            Results.Ok(await s.SetColumnsAsync(job, body, ct))).WithName("SetFrameworkImportColumns");
        fw.MapPost("/imports/{job:guid}/validate", async (Guid job, ImportService s, CancellationToken ct) => Results.Ok(await s.ValidateAsync(job, ct)))
            .WithName("ValidateFrameworkImport");
        fw.MapPost("/imports/{job:guid}/save", async (Guid job, SaveImportRequest? body, ImportService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(job, body ?? new SaveImportRequest(null, null, null, null, null, null, null, null), ct))).WithName("SaveFrameworkImport");
        fw.MapGet("/{id:guid}", async (Guid id, FrameworkService s, CancellationToken ct) => Results.Ok(await s.DetailAsync(id, ct))).WithName("GetFramework").RequireApiScope("frameworks.read");
        fw.MapPatch("/{id:guid}", async (Guid id, FrameworkRequest body, FrameworkService s, CancellationToken ct) => Results.Ok(await s.PatchAsync(id, body, ct)))
            .WithName("PatchFramework");
        fw.MapPost("/{id:guid}/activate", async (Guid id, FrameworkService s, CancellationToken ct) => Results.Ok(await s.SetActiveAsync(id, true, ct)))
            .WithName("ActivateFramework");
        fw.MapPost("/{id:guid}/deactivate", async (Guid id, FrameworkService s, CancellationToken ct) => Results.Ok(await s.SetActiveAsync(id, false, ct)))
            .WithName("DeactivateFramework");
        fw.MapGet("/{id:guid}/domains", async (Guid id, FrameworkService s, CancellationToken ct) => Results.Ok(new { items = (await s.DetailAsync(id, ct)).Framework.Domains }))
            .WithName("ListFrameworkDomains");
        fw.MapPost("/{id:guid}/domains", async (Guid id, DomainRequest body, FrameworkService s, CancellationToken ct) => Results.Ok(await s.AddDomainAsync(id, body, ct)))
            .WithName("AddFrameworkDomain");
        fw.MapGet("/{id:guid}/controls", async (Guid id, string? q, Guid? domain, string? coverage, FrameworkService s, CancellationToken ct) =>
            Results.Ok(new { items = await s.ControlRowsAsync(id, q, domain, coverage, ct) })).WithName("ListFrameworkControls").RequireApiScope("frameworks.read");
        fw.MapPost("/{id:guid}/controls", async (Guid id, ControlRequest body, FrameworkService s, CancellationToken ct) => Results.Ok(await s.AddControlAsync(id, body, ct)))
            .WithName("AddFrameworkControl");
        fw.MapPatch("/{id:guid}/controls/{cid:guid}", async (Guid id, Guid cid, ControlRequest body, FrameworkService s, CancellationToken ct) =>
            Results.Ok(await s.PatchControlAsync(id, cid, body, ct))).WithName("PatchFrameworkControl");
        fw.MapDelete("/{id:guid}/controls/{cid:guid}", async (Guid id, Guid cid, FrameworkService s, CancellationToken ct) =>
            Results.Ok(new { outcome = await s.DeleteControlAsync(id, cid, ct) })).WithName("DeleteFrameworkControl");
        fw.MapGet("/{id:guid}/changes", async (Guid id, FrameworkService s, CancellationToken ct) => Results.Ok(await s.ChangesAsync(id, ct))).WithName("GetFrameworkChanges");

        var ctl = app.MapGroup("/api/v1/controls").WithTags("frameworks").RequireUser();
        ctl.MapGet("/search", async (string? q, int? limit, CmpAccess access, FrameworkService s, CoverageService cov, CancellationToken ct) =>
        {
            access.RequireRead();
            var m = await cov.ModelAsync(ct);
            var t = q?.Trim() ?? "";
            var items = m.Controls.Where(c => c.Status == Domain.ControlStatuses.Active && m.Frameworks.First(f => f.Id == c.FrameworkId).Active)
                .Where(c => t.Length == 0 || c.Code.Contains(t, StringComparison.OrdinalIgnoreCase) || (c.TitleEn?.Contains(t, StringComparison.OrdinalIgnoreCase) ?? false)
                    || (c.TitleAr?.Contains(t, StringComparison.Ordinal) ?? false))
                .Take(Math.Clamp(limit ?? 20, 1, 50)).Select(c => FrameworkService.ControlInfoOf(c, m)).ToList();
            return Results.Ok(new { items });
        }).WithName("SearchControls");
        ctl.MapGet("/{idOrCode}", async (string idOrCode, CoverageReads s, CancellationToken ct) => Results.Ok(await s.ControlPageAsync(idOrCode, ct)))
            .WithName("GetControl").RequireApiScope("frameworks.read");
        ctl.MapGet("/{idOrCode}/evidence.{format}", async (string idOrCode, string format, EvidenceExport s, CancellationToken ct) =>
        {
            if (format is not ("pdf" or "csv")) throw new NotFoundException();
            var (bytes, name, type) = await s.ExportAsync(idOrCode, format, ct);
            return Results.File(bytes, type, name);
        }).WithName("ExportControlEvidence");

        var map = app.MapGroup("/api/v1/mappings").WithTags("frameworks").RequireUser();
        map.MapGet("", async (Guid? document, Guid? version, Guid? control, MappingService s, CoverageReads reads, CmpAccess access, CancellationToken ct) =>
        {
            if (document is { } d) return Results.Ok(await s.ListAsync(d, version, ct));
            if (control is { } c)
            {
                access.RequireCoverage();
                return Results.Ok(new { items = await s.ForControlAsync(c, ct) });
            }
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["document"] = ["required"] });
        }).WithName("ListMappings").RequireApiScope("mappings.read");
        map.MapGet("/clauses", async (Guid document, Guid? version, MappingService s, CancellationToken ct) =>
            Results.Ok(new { items = await s.ClauseOptionsAsync(document, version, ct) })).WithName("ListMappableClauses");
        map.MapGet("/impact", async (Guid document, MappingService s, CmpAccess access, Epms.Modules.Lib.Contracts.IDocumentCatalogue docs, CancellationToken ct) =>
        {
            _ = await docs.GetForUserAsync(document, ct) ?? throw new NotFoundException("document_not_found");
            return Results.Ok(new { items = await s.ImpactAsync(document, ct) });
        }).WithName("GetMappingImpact");
        map.MapPost("", async (MappingRequest body, MappingService s, CancellationToken ct) =>
        {
            var m = await s.AddAsync(body, ct);
            return Results.Created($"/api/v1/mappings/{m.Id}", m);
        }).WithName("AddMapping");
        map.MapPatch("/{id:guid}", async (Guid id, MappingPatch body, MappingService s, CancellationToken ct) => Results.Ok(await s.PatchAsync(id, body, ct)))
            .WithName("PatchMapping");
        map.MapDelete("/{id:guid}", async (Guid id, MappingService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(id, ct);
            return Results.NoContent();
        }).WithName("DeleteMapping");

        var cov = app.MapGroup("/api/v1/coverage").WithTags("frameworks").RequireUser();
        cov.MapGet("/summary", async (CoverageReads s, CancellationToken ct) => Results.Ok(await s.SummaryAsync(ct))).WithName("GetCoverageSummary");
        cov.MapGet("/heatmap", async (CoverageReads s, CmpAccess access, CancellationToken ct) =>
        {
            access.RequireCoverage();
            return Results.Ok(new { items = await s.HeatmapAsync(ct) });
        }).WithName("GetCoverageHeatmap");
        cov.MapGet("/gaps", async (CoverageReads s, CmpAccess access, CancellationToken ct) =>
        {
            access.RequireCoverage();
            return Results.Ok(await s.GapsAsync(ct));
        }).WithName("GetCoverageGaps");
        cov.MapGet("/trend", async (Guid? framework, int? days, CoverageReads s, CmpAccess access, CancellationToken ct) =>
        {
            access.RequireCoverage();
            return Results.Ok(new { items = await s.TrendAsync(framework, days ?? 365, ct) });
        }).WithName("GetCoverageTrend");
        cov.MapGet("/equivalences", async (CoverageReads s, CancellationToken ct) => Results.Ok(await s.EquivalencesAsync(ct))).WithName("ListEquivalences");
        cov.MapPost("/equivalences", async (EquivalenceRequest body, CoverageReads s, CancellationToken ct) => Results.Ok(await s.AddEquivalenceAsync(body, ct)))
            .WithName("AddEquivalence");
        cov.MapDelete("/equivalences/{id:guid}", async (Guid id, CoverageReads s, CancellationToken ct) =>
        {
            await s.RemoveEquivalenceAsync(id, ct);
            return Results.NoContent();
        }).WithName("RemoveEquivalence");

        var sug = app.MapGroup("/api/v1/mapping-suggestions").WithTags("frameworks").RequireUser();
        sug.MapGet("", async (string? status, CoverageReads s, CancellationToken ct) => Results.Ok(new { items = await s.SuggestionsAsync(status ?? "all", ct) }))
            .WithName("ListMappingSuggestions");
        sug.MapPost("/{id:guid}/accept", async (Guid id, CoverageReads s, CancellationToken ct) => Results.Ok(await s.AcceptAsync(id, ct))).WithName("AcceptMappingSuggestion");
        sug.MapPost("/{id:guid}/dismiss", async (Guid id, CoverageReads s, CancellationToken ct) => Results.Ok(await s.DismissAsync(id, ct))).WithName("DismissMappingSuggestion");
        sug.MapPost("/accept-bulk", async (BulkAcceptRequest? body, CoverageReads s, CancellationToken ct) =>
            Results.Ok(await s.AcceptBulkAsync(Math.Clamp(body?.MinConfidence ?? 85, 0, 100), ct))).WithName("AcceptMappingSuggestionsBulk");
    }
}

public sealed record BulkAcceptRequest(decimal? MinConfidence);
