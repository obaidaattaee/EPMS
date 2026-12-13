using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Modules.Trn.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Epms.Modules.Trn.Endpoints;

/// <summary>Training and quiz endpoints under /api/v1/trn (M11 §6).</summary>
internal static class TrnEndpoints
{
    private static string Lang(string? lang) => lang == "ar" ? "ar" : "en";

    public static void Map(IEndpointRouteBuilder app)
    {
        var trn = app.MapGroup("/api/v1/trn").WithTags("trn").RequireUser();

        // ── Quiz builder ──
        trn.MapGet("/documents/{docId:guid}/quiz", async (Guid docId, Guid? version, string? lang, QuizBuilderService s, CancellationToken ct) =>
            Results.Ok(await s.ForDocumentAsync(docId, version, Lang(lang), ct))).WithName("GetDocumentQuiz");
        trn.MapGet("/versions/{versionId:guid}/quiz", async (Guid versionId, string? lang, QuizBuilderService s, CancellationToken ct) =>
            Results.Ok(await s.GetAsync(versionId, Lang(lang), ct))).WithName("GetQuiz");
        trn.MapPut("/versions/{versionId:guid}/quiz", async (Guid versionId, string? lang, QuizSaveRequest body, QuizBuilderService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(versionId, body, Lang(lang), ct))).WithName("SaveQuiz");
        trn.MapPost("/versions/{versionId:guid}/quiz/questions/{id:guid}/accept", async (Guid versionId, Guid id, string? lang, QuizBuilderService s, CancellationToken ct) =>
            Results.Ok(await s.AcceptAsync(versionId, id, Lang(lang), ct))).WithName("AcceptQuizQuestion");
        trn.MapPost("/versions/{versionId:guid}/quiz/questions/{id:guid}/discard", async (Guid versionId, Guid id, string? lang, QuizBuilderService s, CancellationToken ct) =>
            Results.Ok(await s.DiscardAsync(versionId, id, Lang(lang), ct))).WithName("DiscardQuizQuestion");
        trn.MapPost("/versions/{versionId:guid}/quiz/copy-from/{fromVersionId:guid}", async (Guid versionId, Guid fromVersionId, string? lang, QuizBuilderService s, CancellationToken ct) =>
            Results.Ok(await s.CopyFromAsync(versionId, fromVersionId, Lang(lang), ct))).WithName("CopyQuiz");
        trn.MapGet("/versions/{versionId:guid}/quiz/stats", async (Guid versionId, string? lang, QuizStatsService s, CancellationToken ct) =>
            Results.Ok(await s.StatsAsync(versionId, Lang(lang), ct))).WithName("GetQuizStats");
        trn.MapPost("/versions/{versionId:guid}/users/{userId:guid}/extra-attempt", async (Guid versionId, Guid userId, ExtraAttemptRequest body, QuizStatsService s, CancellationToken ct) =>
        {
            await s.GrantAsync(versionId, userId, body, ct);
            return Results.NoContent();
        }).WithName("GrantExtraAttempt");

        // ── Runner ──
        trn.MapPost("/versions/{versionId:guid}/attempts", async (Guid versionId, StartAttemptRequest body, AttemptService s, CancellationToken ct) =>
            Results.Ok(await s.StartAsync(versionId, body, ct))).WithName("StartQuizAttempt");
        trn.MapPost("/attempts/{id:guid}/submit", async (Guid id, SubmitRequest body, AttemptService s, CancellationToken ct) =>
            Results.Ok(await s.SubmitAsync(id, body, ct))).WithName("SubmitQuizAttempt");

        // ── Learning aids ──
        trn.MapGet("/versions/{versionId:guid}/learning", async (Guid versionId, string? lang, LearningService s, CancellationToken ct) =>
            Results.Ok(await s.ReadAsync(versionId, Lang(lang), ct))).WithName("GetLearning");
        trn.MapGet("/documents/{docId:guid}/learning", async (Guid docId, string? lang, LearningService s, CancellationToken ct) =>
            await s.PublishedVersionAsync(docId, ct) is { } v ? Results.Ok(await s.ReadAsync(v, Lang(lang), ct)) : Results.NoContent()).WithName("GetDocumentLearning");
        trn.MapGet("/versions/{versionId:guid}/learning/edit", async (Guid versionId, LearningService s, CancellationToken ct) =>
            Results.Ok(await s.EditorAsync(versionId, ct))).WithName("GetLearningEditor");
        trn.MapPut("/versions/{versionId:guid}/learning", async (Guid versionId, LearningSaveRequest body, LearningService s, CancellationToken ct) =>
            Results.Ok(await s.SaveAsync(versionId, body, ct))).WithName("SaveLearning");
        trn.MapPost("/learning/{id:guid}/accept", async (Guid id, LearningService s, CancellationToken ct) =>
            Results.Ok(await s.AcceptAsync(id, ct))).WithName("AcceptLearningAid");
        trn.MapPost("/learning/{id:guid}/discard", async (Guid id, LearningService s, CancellationToken ct) =>
            Results.Ok(await s.DiscardAsync(id, ct))).WithName("DiscardLearningAid");

        // ── LMS ──
        trn.MapGet("/documents/{docId:guid}/lms-links", async (Guid docId, LmsService s, CancellationToken ct) =>
            Results.Ok(await s.ListAsync(docId, ct))).WithName("GetLmsLinks");
        trn.MapPost("/documents/{docId:guid}/lms-links", async (Guid docId, LmsLinkRequest body, LmsService s, CancellationToken ct) =>
            Results.Ok(await s.AddAsync(docId, body, ct))).WithName("AddLmsLink");
        trn.MapDelete("/documents/{docId:guid}/lms-links/{linkId:guid}", async (Guid docId, Guid linkId, LmsService s, CancellationToken ct) =>
        {
            await s.RemoveAsync(docId, linkId, ct);
            return Results.NoContent();
        }).WithName("RemoveLmsLink");
        trn.MapPost("/lms/completions", async (LmsCompletionRequest body, LmsService s, CancellationToken ct) =>
        {
            var (created, result) = await s.CompleteAsync(body, ct);
            return created ? Results.Created((string?)null, result) : Results.Ok(result);
        }).WithName("RecordLmsCompletion");
    }
}
