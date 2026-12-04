using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Modules.Sample.Application;
using Epms.Modules.Sample.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Epms.Modules.Sample.Endpoints;

/// <summary>Thin endpoints: bind → authorize → call handler → map result.</summary>
internal static class SampleEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/sample/items").WithTags("sample").RequireUser()
            .RequirePermission(SamplePermissions.Use);

        g.MapGet("", async (string? cursor, int? limit, ItemHandlers h, CancellationToken ct) =>
            Results.Ok(await h.ListAsync(cursor, limit, ct))).WithName("ListSampleItems");

        g.MapGet("/{id:guid}", async (Guid id, HttpContext http, ItemHandlers h, CancellationToken ct) =>
        {
            var item = await h.GetAsync(id, ct);
            ETags.Set(http, item.Version);
            return Results.Ok(item);
        }).WithName("GetSampleItem");

        g.MapPost("", async (CreateItemRequest body, HttpContext http, ItemHandlers h, CancellationToken ct) =>
        {
            var item = await h.CreateAsync(body, ct);
            ETags.Set(http, item.Version);
            return Results.Created($"/api/v1/sample/items/{item.Id}", item);
        }).WithName("CreateSampleItem");

        g.MapPut("/{id:guid}", async (Guid id, UpdateItemRequest body, HttpContext http, ItemHandlers h, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(http.Request.Headers.IfMatch)) throw new EpmsProblemException(428, "precondition_required");
            var item = await h.UpdateAsync(id, body, v =>
            {
                try { ETags.RequireMatch(http, v); return true; }
                catch (PreconditionFailedException) { return false; }
            }, ct);
            ETags.Set(http, item.Version);
            return Results.Ok(item);
        }).WithName("UpdateSampleItem");
    }
}
