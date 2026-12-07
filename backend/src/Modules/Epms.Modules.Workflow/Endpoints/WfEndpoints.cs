using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Workflow.Application;
using Epms.Modules.Workflow.Contracts;
using Epms.Modules.Workflow.Domain;
using Epms.Modules.Workflow.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Epms.Modules.Workflow.Endpoints;

public sealed record DecisionRequest(string Decision, string? Comment);
public sealed record DelegateTaskRequest(Guid ToUserId, string? Note);
public sealed record ReassignRequest(Guid ToUserId, string Reason);
public sealed record ReasonRequest(string Reason);
public sealed record InfoReplyRequest(string Body);
public sealed record ValidateRequest(WfGraph Graph, WfNode? FastTrackExec);

/// <summary>Workflow endpoints under /api/v1/wf (M08 §6).</summary>
internal static class WfEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var wf = app.MapGroup("/api/v1/wf").WithTags("wf").RequireUser();

        // ── Templates (config.documents) ──
        wf.MapGet("/templates", async (TemplateService s, CancellationToken ct) => Results.Ok(await s.ListAsync(ct))).WithName("ListWorkflowTemplates");
        wf.MapPost("/templates", async (CreateTemplateRequest body, TemplateService s, CancellationToken ct) =>
        {
            var d = await s.CreateAsync(body, ct);
            return Results.Created($"/api/v1/wf/templates/{d.Id}/draft", d);
        }).WithName("CreateWorkflowTemplate");
        wf.MapPost("/templates/{id:guid}/clone", async (Guid id, TemplateService s, CancellationToken ct) =>
        {
            var d = await s.CloneAsync(id, ct);
            return Results.Created($"/api/v1/wf/templates/{d.Id}/draft", d);
        }).WithName("CloneWorkflowTemplate");
        wf.MapGet("/templates/{id:guid}/draft", async (Guid id, TemplateService s, CancellationToken ct) => Results.Ok(await s.GetDraftAsync(id, ct)))
            .WithName("GetWorkflowDraft");
        wf.MapPut("/templates/{id:guid}/draft", async (Guid id, SaveDraftRequest body, TemplateService s, CancellationToken ct) => Results.Ok(await s.SaveDraftAsync(id, body, ct)))
            .WithName("SaveWorkflowDraft");
        wf.MapPost("/templates/validate", async (ValidateRequest body, TemplateService s, IPermissionService p, CancellationToken ct) =>
        {
            p.Require(WfPermissions.ConfigDocuments);
            return Results.Ok(new { errors = await s.ValidateAsync(body.Graph, body.FastTrackExec, ct) });
        }).WithName("ValidateWorkflowGraph");
        wf.MapPost("/templates/{id:guid}/simulate", async (Guid id, SimulateRequest body, TemplateService s, CancellationToken ct) => Results.Ok(await s.SimulateAsync(id, body, ct)))
            .WithName("SimulateWorkflow");
        wf.MapPost("/templates/{id:guid}/publish", async (Guid id, TemplateService s, CancellationToken ct) => Results.Ok(await s.PublishAsync(id, ct)))
            .WithName("PublishWorkflow");
        wf.MapGet("/designer-options", async (TemplateService s, CancellationToken ct) => Results.Ok(await s.OptionsAsync(ct))).WithName("GetWorkflowDesignerOptions");

        // ── Submission (doc.submit, own or all) ──
        wf.MapGet("/submissions/preview", async (Guid versionId, string? changeClass, bool? fastTrack, SubmissionService s, CancellationToken ct) =>
            Results.Ok(await s.PreviewAsync(versionId, changeClass, fastTrack ?? false, ct))).WithName("PreviewSubmission");
        wf.MapPost("/submissions", async (SubmitRequest body, SubmissionService s, CancellationToken ct) =>
        {
            var r = await s.SubmitAsync(body, ct);
            return Results.Created($"/api/v1/wf/instances/{r.InstanceId}", r);
        }).WithName("SubmitForApproval");

        // ── Inbox and tasks ──
        wf.MapGet("/tasks/mine", async (string? kind, InboxService s, CancellationToken ct) => Results.Ok(await s.MineAsync(kind, ct))).WithName("ListMyApprovals");
        wf.MapGet("/tasks/mine/count", async (InboxService s, CancellationToken ct) => Results.Ok(new { count = await s.CountAsync(ct) })).WithName("CountMyApprovals");
        wf.MapGet("/tasks/{task}", async (string task, InboxService s, CancellationToken ct) => Results.Ok(await s.GetAsync(task, ct))).WithName("GetApprovalTask");
        wf.MapGet("/tasks/{task}/redline", async (string task, string? lang, InboxService s, CancellationToken ct) =>
            await s.RedlineAsync(task, lang, ct) is { } r ? Results.Ok(r) : Results.NoContent()).WithName("GetApprovalRedline");
        wf.MapGet("/tasks/{task}/content", async (string task, string? lang, InboxService s, CancellationToken ct) =>
            Results.Ok(await s.FullTextAsync(task, lang, ct))).WithName("GetApprovalContent");
        wf.MapGet("/tasks/{task}/delegates", async (string task, InboxService s, AssigneeResolver resolver, CancellationToken ct) =>
            Results.Ok(await s.EligibleDelegatesAsync(task, resolver, ct))).WithName("ListEligibleDelegates");
        wf.MapPost("/tasks/{taskId:guid}/decision", async (Guid taskId, DecisionRequest body, ApprovalEngine e, CancellationToken ct) =>
            Results.Ok(await e.DecideAsync(taskId, body.Decision, body.Comment, ct))).WithName("DecideApprovalTask");
        wf.MapPost("/tasks/{taskId:guid}/delegate", async (Guid taskId, DelegateTaskRequest body, ApprovalEngine e, CancellationToken ct) =>
        {
            var t = await e.DelegateTaskAsync(taskId, body.ToUserId, body.Note, ct);
            return Results.Ok(new { taskId = t.Id, code = t.Code });
        }).WithName("DelegateApprovalTask");
        wf.MapPost("/tasks/{taskId:guid}/reassign", async (Guid taskId, ReassignRequest body, ApprovalEngine e, CancellationToken ct) =>
        {
            var t = await e.ReassignAsync(taskId, body.ToUserId, body.Reason, ct);
            return Results.Ok(new { taskId = t.Id, code = t.Code });
        }).WithName("ReassignApprovalTask");
        wf.MapPost("/instances/{id:guid}/cancel", async (Guid id, ReasonRequest body, ApprovalEngine e, CancellationToken ct) =>
        {
            await e.CancelAsync(id, body.Reason, ct);
            return Results.NoContent();
        }).WithName("CancelApprovalInstance");
        wf.MapPost("/instances/{id:guid}/info-reply", async (Guid id, InfoReplyRequest body, ApprovalEngine e, CancellationToken ct) =>
        {
            await e.InfoReplyAsync(id, body.Body, ct);
            return Results.NoContent();
        }).WithName("ReplyToInfoRequest");
        wf.MapGet("/instances/{id:guid}/comments", async (Guid id, InboxService s, CancellationToken ct) => Results.Ok(await s.CommentsAsync(id, ct)))
            .WithName("ListApprovalComments");
        wf.MapPost("/instances/{id:guid}/comments", async (Guid id, CommentRequest body, InboxService s, CancellationToken ct) =>
            Results.Ok(await s.AddCommentAsync(id, body, ct))).WithName("AddApprovalComment");
        wf.MapGet("/subjects/{versionId:guid}/latest", async (Guid versionId, WfDbContext db, InboxService s, CancellationToken ct) =>
        {
            // The newest instance of a version and the caller's way into it (editor banner: "In review · open task").
            var i = await db.Instances.AsNoTracking().Where(x => x.SubjectKind == SubjectKinds.DocumentVersion && x.SubjectId == versionId)
                .OrderByDescending(x => x.StartedAt).FirstOrDefaultAsync(ct);
            if (i is null || !await s.CanViewAsync(i, ct)) return Results.NoContent();
            var task = await db.Tasks.AsNoTracking().Where(t => t.InstanceId == i.Id).OrderByDescending(t => t.Status == TaskStatuses.Open).ThenByDescending(t => t.CreatedAt)
                .Select(t => new { t.Id, t.Number }).FirstOrDefaultAsync(ct);
            return Results.Ok(new { instanceId = i.Id, i.Status, i.EndReason, taskCode = task is null ? null : $"WT-{task.Number}" });
        }).WithName("GetLatestApprovalForVersion");

        // ── Delegations (own; config.org for anyone) ──
        wf.MapGet("/delegations", async (Guid? userId, DelegationService s, CancellationToken ct) => Results.Ok(await s.ListAsync(userId, ct))).WithName("ListDelegations");
        wf.MapPost("/delegations", async (DelegationRequest body, DelegationService s, CancellationToken ct) => Results.Ok(await s.CreateAsync(body, ct)))
            .WithName("CreateDelegation");
        wf.MapDelete("/delegations/{id:guid}", async (Guid id, DelegationService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(id, ct);
            return Results.NoContent();
        }).WithName("DeleteDelegation");

        // ── Development only: age a task by N working days, then run the SLA sweep (demo step 7) ──
        if (app.ServiceProvider.GetRequiredService<IHostEnvironment>().IsDevelopment())
        {
            wf.MapPost("/dev/sla", async (string? task, int? workingDays, WfDbContext db, IUnitOfWork uow, ITenantCalendar calendar, SlaSweepJob job, InboxService inbox,
                CancellationToken ct) =>
            {
                if (task is not null)
                {
                    var (t, _) = await inbox.VisibleAsync(task, ct);
                    var shift = Math.Clamp(workingDays ?? 5, 1, 30);
                    await calendar.GetAsync(ct);
                    await uow.ExecuteAsync(async c =>
                    {
                        var row = await db.Tasks.FirstAsync(x => x.Id == t.Id, c);
                        if (row.Status != TaskStatuses.Open || row.DueAt is not { } due) throw new EpmsProblemException(409, "task_closed");
                        var tz = calendar.TimeZone;
                        row.DueAt = SlaMath.EndOfDay(SlaMath.AddWorkingDays(SlaMath.LocalDay(due, tz), -shift, calendar.IsWorkingDay), tz);
                        row.CreatedAt = row.CreatedAt.AddDays(-shift * 7 / 5);
                    }, ct);
                }
                return Results.Ok(await job.SweepAsync(ct));
            }).WithName("DevRunSlaSweep").ExcludeFromDescription();
        }
    }
}
