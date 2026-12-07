using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Security;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Workflow.Contracts;
using Epms.Modules.Workflow.Domain;
using Epms.Modules.Workflow.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Workflow.Application;

public sealed record SubmitRequest(Guid VersionId, string? ChangeSummaryEn, string? ChangeSummaryAr, string? ChangeClass, DateOnly? EffectiveDate,
    bool FastTrack = false, string? Justification = null);

public sealed record SubmitResult(Guid InstanceId, string TemplateName, IReadOnlyList<Guid> Assignees);

public sealed record SubmissionPreview(Guid VersionId, string MasterLanguage, string? ChangeClass, string? ChangeSummaryEn, string? ChangeSummaryAr,
    string? SuggestedChangeClass, IReadOnlyList<string> Blockers, Guid? TemplateId, string? TemplateNameEn, string? TemplateNameAr, SimulationResult? Route);

/// <summary>
/// The submission gate (WF-05, BR-01, UC-03 step 7): checks the editor's pre-submit list, owner, planned effective date, change summary and
/// class and the type's required metadata, picks the workflow, then (one transaction) stores the change info, freezes the version (M05) and
/// starts the instance. A resubmission after Return restarts where the template says (BR-05).
/// </summary>
internal sealed class SubmissionService(WfDbContext db, IUnitOfWork uow, IVersionQueries versions, IVersionCommands versionCommands, IVersionLifecycle lifecycle,
    IDocumentCatalogue docs, IMetadataSchema metadata, ISubmitReadiness readiness, ApprovalEngine engine, IPermissionService permissions, ICurrentUser me,
    TemplateService templates)
{
    private Guid Me() => Guid.TryParse(me.UserId, out var id) ? id : throw new EpmsProblemException(401, "unauthenticated");

    private async Task<(DocumentVersionInfo V, DocumentInfo D)> LoadAsync(Guid versionId, CancellationToken ct)
    {
        var v = await versions.GetAsync(versionId, ct) ?? throw new NotFoundException("version_not_found");
        var d = await docs.GetAsync(v.DocumentId, ct) ?? throw new NotFoundException("document_not_found");
        var actor = Me();
        // doc.submit (all), or (own) on documents the caller owns, authors or edited.
        var scopes = permissions.ScopesOf(WfPermissions.Submit);
        var own = d.OwnerId == actor || v.AuthorId == actor || v.CoAuthorIds.Contains(actor) || v.Editors.Contains(actor);
        if (!(scopes.Contains("all") || (scopes.Contains("own") && own))) throw new ForbiddenException();
        return (v, d);
    }

    private static readonly string[] Classes = ["major", "minor"];

    internal async Task<List<string>> BlockersAsync(DocumentVersionInfo v, DocumentInfo d, SubmitRequest r, CancellationToken ct)
    {
        var blockers = new List<string>();
        foreach (var c in await readiness.ChecksAsync(v.Id, ct)) if (!c.Ok) blockers.Add($"check:{c.Key}");
        if (d.OwnerId == Guid.Empty) blockers.Add("owner_missing");
        if (r.EffectiveDate is null) blockers.Add("effective_date_missing");
        var en = r.ChangeSummaryEn?.Trim();
        var ar = r.ChangeSummaryAr?.Trim();
        if (string.IsNullOrEmpty(en) && d.MasterLanguage != "ar" || d.MasterLanguage == "ar" && (string.IsNullOrEmpty(ar) || string.IsNullOrEmpty(en)))
            blockers.Add("change_summary_missing");
        if (r.ChangeClass is null || !Classes.Contains(r.ChangeClass)) blockers.Add("change_class_missing");
        var check = await metadata.ValidateAsync(d.TypeCode, d.Custom, ct);
        foreach (var e in check.Errors) blockers.Add($"metadata:{e.Key}");
        if (v.WhatChangedAiSourced && !v.WhatChangedConfirmed) blockers.Add("what_changed_unconfirmed");
        return blockers;
    }

    /// <summary>The dialog's data: current change info, blockers so far and the workflow it would take with its resolved people.</summary>
    public async Task<SubmissionPreview> PreviewAsync(Guid versionId, string? changeClass, bool fastTrack, CancellationToken ct)
    {
        var (v, d) = await LoadAsync(versionId, ct);
        var cls = changeClass ?? v.ChangeClass ?? (v.BasedOnVersionId is null ? "major" : "minor");
        var blockers = await BlockersAsync(v, d, new SubmitRequest(v.Id, v.ChangeSummaryEn ?? "x", v.ChangeSummaryAr ?? "x", cls, DateOnly.MinValue, fastTrack), ct);
        var facts = await engine.Subject(SubjectKinds.DocumentVersion).GetFactsAsync(v.Id, ct) ?? throw new NotFoundException("version_not_found");
        facts = facts with { ChangeClass = cls };
        var sel = await engine.SelectAsync(SubjectKinds.DocumentVersion, facts, fastTrack, null, ct);
        SimulationResult? route = null;
        if (sel is { } s)
            route = await templates.SimulateGraphAsync(s.Template.Id, WfGraph.Parse(s.Version.Graph), fastTrack && !s.Version.FastTrack ? ApprovalEngine.FastTrackExec(s.Version) : null, facts, ct);
        else blockers.Add("no_workflow_configured");
        return new SubmissionPreview(v.Id, d.MasterLanguage, v.ChangeClass, v.ChangeSummaryEn, v.ChangeSummaryAr, cls, blockers, sel?.Template.Id,
            sel?.Version.NameEn, sel?.Version.NameAr, route);
    }

    public async Task<SubmitResult> SubmitAsync(SubmitRequest r, CancellationToken ct)
    {
        var (v, d) = await LoadAsync(r.VersionId, ct);
        if (!v.IsDraft) throw new EpmsProblemException(409, v.Status == "in_review" ? "already_submitted" : "version_locked");
        var blockers = await BlockersAsync(v, d, r, ct);
        var facts = await engine.Subject(SubjectKinds.DocumentVersion).GetFactsAsync(v.Id, ct) ?? throw new NotFoundException("version_not_found");
        if (r.ChangeClass is not null && await engine.SelectAsync(SubjectKinds.DocumentVersion, facts with { ChangeClass = r.ChangeClass }, r.FastTrack, null, ct) is null)
            blockers.Add("no_workflow_configured");
        if (blockers.Count > 0) throw new EpmsProblemException(422, "submission_blocked", new Dictionary<string, string[]> { ["blockers"] = [.. blockers] });
        if (r.FastTrack && (r.Justification?.Trim().Length ?? 0) < ApprovalEngine.MinJustification) throw new EpmsProblemException(422, "justification_too_short");

        // BR-05: after a Return, restart from the step the template names (the first step, or the one that returned it).
        var previous = await db.Instances.AsNoTracking().Where(i => i.SubjectKind == SubjectKinds.DocumentVersion && i.SubjectId == v.Id)
            .OrderByDescending(i => i.StartedAt).FirstOrDefaultAsync(ct);
        var restart = previous is { Status: InstanceStatuses.Returned } ? previous.EndReason : null;

        return await uow.ExecuteAsync(async c =>
        {
            await versionCommands.SetChangeInfoAsync(v.Id, new ChangeInfo(r.ChangeClass, r.ChangeSummaryEn, r.ChangeSummaryAr, v.WhatChangedEn, v.WhatChangedAr, null, false), c);
            await lifecycle.SubmitAsync(v.Id, c);
            await uow.FlushAsync(c); // the engine reads the change class and the frozen hash through the Versions queries
            var started = await engine.StartCoreAsync(SubjectKinds.DocumentVersion, v.Id,
                new StartOptions(r.FastTrack, r.Justification, restart), r.EffectiveDate, previous?.Id, c);
            return new SubmitResult(started.InstanceId, started.TemplateName, started.FirstAssignees);
        }, ct);
    }
}
