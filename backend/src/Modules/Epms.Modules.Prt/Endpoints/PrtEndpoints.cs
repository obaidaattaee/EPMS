using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Modules.Prt.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Epms.Modules.Prt.Endpoints;

/// <summary>Employee portal endpoints under /api/v1/prt (M12 §6). The library list and favourites stay on /api/v1/lib (M03).</summary>
internal static class PrtEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var prt = app.MapGroup("/api/v1/prt").WithTags("prt").RequireUser();

        prt.MapGet("/tasks", async (string? type, HomeService s, CancellationToken ct) => Results.Ok(await s.TasksAsync(type, ct))).WithName("ListMyTasks");
        prt.MapGet("/tasks/count", async (HomeService s, CancellationToken ct) => Results.Ok(new { count = (await s.TasksAsync(null, ct)).Items.Count }))
            .WithName("CountMyTasks");
        prt.MapGet("/home", async (HomeService s, CancellationToken ct) => Results.Ok(await s.HomeAsync(ct))).WithName("GetHome");
        prt.MapGet("/me/acknowledgment-states", async (HomeService s, CancellationToken ct) => Results.Ok(new { items = await s.AckStatesAsync(ct) }))
            .WithName("ListMyAcknowledgmentStates");

        prt.MapPost("/documents/{docId:guid}/questions", async (Guid docId, AskRequest body, QuestionService s, CancellationToken ct) =>
            Results.Ok(await s.AskAsync(docId, body, ct))).WithName("AskOwner");
        prt.MapGet("/questions", async (string? role, string? status, Guid? document, QuestionService s, CancellationToken ct) =>
            Results.Ok(new { items = await s.ListAsync(role, status, document, ct) })).WithName("ListQuestions");
        prt.MapGet("/questions/{id:guid}", async (Guid id, QuestionService s, CancellationToken ct) => Results.Ok(await s.GetAsync(id, ct))).WithName("GetQuestion");
        prt.MapPost("/questions/{id:guid}/answer", async (Guid id, AnswerRequest body, QuestionService s, CancellationToken ct) =>
            Results.Ok(await s.AnswerAsync(id, body, ct))).WithName("AnswerQuestion");
        prt.MapPost("/questions/{id:guid}/promote", async (Guid id, PromoteRequest body, QuestionService s, CancellationToken ct) =>
            Results.Ok(await s.PromoteAsync(id, body, ct))).WithName("PromoteQuestion");
    }
}
