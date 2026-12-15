using System.Text.Json.Nodes;
using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Workflow.Contracts;
using Epms.Modules.Workflow.Domain;
using Epms.Modules.Workflow.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Workflow.Application;

public sealed record TemplateRow(Guid Id, string Key, string NameEn, string NameAr, string SubjectKind, string Status, int Version, bool DraftDirty,
    IReadOnlyList<string> Glyphs, Selector Selector, int InFlight, int Priority, DateTimeOffset UpdatedAt);

public sealed record TemplateDraft(Guid Id, string Key, string NameEn, string NameAr, string SubjectKind, string Status, int CurrentVersion, int DraftVersion,
    bool DraftDirty, int Priority, WfGraph Graph, Selector Selector, string RestartFrom, bool FastTrack, WfNode? FastTrackExec, int InFlight,
    int InFlightOnCurrent, bool SodPolicyOn, DateTimeOffset UpdatedAt);

public sealed record SaveDraftRequest(string NameEn, string NameAr, int? Priority, WfGraph Graph, Selector Selector, string RestartFrom, bool FastTrack,
    WfNode? FastTrackExec);

public sealed record CreateTemplateRequest(string NameEn, string NameAr, string? SubjectKind);

public sealed record SimulateRequest(string? DocumentCode, Guid? VersionId, string? Classification, string? ChangeClass, bool FastTrack);
public sealed record SimulatedPerson(Guid Id, string NameEn, string? NameAr, Guid? DelegatedFrom, string Source);
public sealed record SimulatedStep(string NodeId, string Kind, string NameEn, string NameAr, string Rule, int? QuorumN, int SlaDays,
    IReadOnlyList<SimulatedUnit> Units);
public sealed record SimulatedUnit(string NodeId, string NameEn, string NameAr, int SlaDays, IReadOnlyList<SimulatedPerson> People, bool Unassignable);
public sealed record SimulatedCondition(string NodeId, string NameEn, string NameAr, bool Outcome);
public sealed record SimulationResult(string Subject, string TitleEn, string TitleAr, IReadOnlyList<SimulatedStep> Steps, IReadOnlyList<SimulatedCondition> Conditions,
    int EstimatedWorkingDays, DateOnly EstimatedDue);

public sealed record AssigneeOptions(IReadOnlyList<RoleSummary> Roles, IReadOnlyList<GroupInfo> Groups, IReadOnlyList<OrgUnitInfo> Units,
    IReadOnlyList<MetadataFieldInfo> Fields, IReadOnlyList<DocumentTypeInfo> DocTypes, bool SodPolicyOn, bool CanManageSod);

/// <summary>Workflow templates (WF-01, WF-11): list, draft editing, clone, simulate and publish to an immutable version. Permission config.documents.</summary>
internal sealed class TemplateService(WfDbContext db, IUnitOfWork uow, IPermissionService permissions, IAuditWriter audit, IOutbox outbox, IClock clock,
    ICurrentUser me, IUserDirectory users, IOrgDirectory org, IMetadataSchema metadata, IDocumentTypeCatalogue types, ISeparationOfDuties sod,
    AssigneeResolver resolver, IDocumentCatalogue docs, IEnumerable<IApprovalSubject> subjects, ITenantCalendar calendar,
    Epms.Modules.Versions.Contracts.IVersionQueries versions, IEnumerable<IConfigHistoryRecorder> history)
{
    private void Require() => permissions.Require(WfPermissions.ConfigDocuments);
    private Guid? Me() => Guid.TryParse(me.UserId, out var id) ? id : null;

    private async Task<Dictionary<Guid, (int All, int OnCurrent)>> InFlightAsync(CancellationToken ct)
    {
        var rows = await (from i in db.Instances.AsNoTracking()
                          join v in db.TemplateVersions.AsNoTracking() on i.TemplateVersionId equals v.Id
                          join t in db.Templates.AsNoTracking() on v.TemplateId equals t.Id
                          where i.Status == InstanceStatuses.Running || i.Status == InstanceStatuses.InfoRequested
                          select new { v.TemplateId, v.Version, t.CurrentVersion }).ToListAsync(ct);
        return rows.GroupBy(r => r.TemplateId).ToDictionary(g => g.Key, g => (g.Count(), g.Count(x => x.Version == x.CurrentVersion)));
    }

    public async Task<IReadOnlyList<TemplateRow>> ListAsync(CancellationToken ct)
    {
        Require();
        var templates = await db.Templates.AsNoTracking().OrderBy(t => t.Priority).ThenBy(t => t.NameEn).ToListAsync(ct);
        var current = await db.TemplateVersions.AsNoTracking().ToListAsync(ct);
        var flight = await InFlightAsync(ct);
        return templates.Select(t =>
        {
            var v = current.FirstOrDefault(x => x.TemplateId == t.Id && x.Version == t.CurrentVersion);
            var graph = WfGraph.Parse(v?.Graph ?? t.DraftGraph);
            return new TemplateRow(t.Id, t.Key, t.NameEn, t.NameAr, t.SubjectKind, t.Status, t.CurrentVersion, t.DraftDirty, graph.Glyphs(),
                Selector.Parse(v?.Selector ?? t.DraftSelector), flight.GetValueOrDefault(t.Id).All, t.Priority, t.UpdatedAt);
        }).ToList();
    }

    public async Task<TemplateDraft> GetDraftAsync(Guid id, CancellationToken ct)
    {
        Require();
        var t = await db.Templates.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("workflow_not_found");
        var flight = (await InFlightAsync(ct)).GetValueOrDefault(t.Id);
        return new TemplateDraft(t.Id, t.Key, t.NameEn, t.NameAr, t.SubjectKind, t.Status, t.CurrentVersion, t.CurrentVersion + 1, t.DraftDirty || t.CurrentVersion == 0,
            t.Priority, WfGraph.Parse(t.DraftGraph), Selector.Parse(t.DraftSelector), t.DraftRestartFrom, t.DraftFastTrack,
            t.DraftFastTrackExec is { } x ? JsonSerializer.Deserialize<WfNode>(x, WfGraph.Json) : null, flight.All, flight.OnCurrent,
            await sod.PolicyEnabledAsync(ct), t.UpdatedAt);
    }

    public async Task<AssigneeOptions> OptionsAsync(CancellationToken ct)
    {
        Require();
        var fields = new List<MetadataFieldInfo>();
        var allTypes = await types.ListAsync(false, ct);
        foreach (var ty in allTypes) foreach (var f in await metadata.FieldsForAsync(ty.Code, ct)) if (fields.All(x => x.Key != f.Key)) fields.Add(f);
        return new AssigneeOptions(await users.ListRolesAsync(ct), (await org.GroupsAsync(ct)).Where(g => g.Active).ToList(),
            (await org.UnitsAsync(ct)).Where(u => u.Active).ToList(), fields, allTypes, await sod.PolicyEnabledAsync(ct),
            permissions.Has(IamPermissions.SodPolicyManage));
    }

    public Task<TemplateDraft> CreateAsync(CreateTemplateRequest body, CancellationToken ct)
    {
        Require();
        if (string.IsNullOrWhiteSpace(body.NameEn) || string.IsNullOrWhiteSpace(body.NameAr)) throw new EpmsProblemException(422, "name_required");
        var kind = body.SubjectKind ?? SubjectKinds.DocumentVersion;
        if (!SubjectKinds.All.Contains(kind)) throw new EpmsProblemException(422, "unknown_subject_kind");
        return uow.ExecuteAsync(async c =>
        {
            var t = new WfTemplate
            {
                Id = Guid.CreateVersion7(), Key = await UniqueKeyAsync(Slug(body.NameEn), c), NameEn = body.NameEn.Trim(), NameAr = body.NameAr.Trim(), SubjectKind = kind,
                Status = TemplateStatuses.Draft, DraftGraph = StarterGraph().ToJson(), DraftSelector = new Selector().ToJson(), DraftDirty = true,
                UpdatedAt = clock.UtcNow, UpdatedBy = Me(),
            };
            db.Templates.Add(t);
            audit.Record("wf.template.created", "wf.template", t.Key, null, new { t.NameEn, t.SubjectKind });
            return t.Id;
        }, ct).ContinueWith(x => GetDraftAsync(x.Result, ct), ct, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default).Unwrap();
    }

    /// <summary>A new template starts with one step: the document department's head.</summary>
    private static WfGraph StarterGraph() => new([
        new WfNode { Id = "n1", Kind = NodeKinds.Step, NameEn = "Unit head review", NameAr = "مراجعة رئيس الوحدة", Assignee = new AssigneeSpec(AssigneeTypes.Head, Unit: "document"), SlaDays = 3 },
    ]);

    public async Task<TemplateDraft> CloneAsync(Guid id, CancellationToken ct)
    {
        Require();
        var newId = await uow.ExecuteAsync(async c =>
        {
            var src = await db.Templates.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException("workflow_not_found");
            var v = await db.TemplateVersions.AsNoTracking().FirstOrDefaultAsync(x => x.TemplateId == id && x.Version == src.CurrentVersion, c);
            var t = new WfTemplate
            {
                Id = Guid.CreateVersion7(), Key = await UniqueKeyAsync(src.Key + "-copy", c), NameEn = src.NameEn + " (copy)", NameAr = src.NameAr + " (نسخة)",
                SubjectKind = src.SubjectKind, Status = TemplateStatuses.Draft, Priority = src.Priority + 1, DraftGraph = v?.Graph ?? src.DraftGraph,
                DraftSelector = v?.Selector ?? src.DraftSelector, DraftRestartFrom = v?.RestartFrom ?? src.DraftRestartFrom, DraftFastTrack = v?.FastTrack ?? src.DraftFastTrack,
                DraftFastTrackExec = v?.FastTrackExec ?? src.DraftFastTrackExec, DraftDirty = true, UpdatedAt = clock.UtcNow, UpdatedBy = Me(),
            };
            db.Templates.Add(t);
            audit.Record("wf.template.cloned", "wf.template", t.Key, null, new { from = src.Key });
            return t.Id;
        }, ct);
        return await GetDraftAsync(newId, ct);
    }

    public async Task<TemplateDraft> SaveDraftAsync(Guid id, SaveDraftRequest body, CancellationToken ct)
    {
        Require();
        if (string.IsNullOrWhiteSpace(body.NameEn) || string.IsNullOrWhiteSpace(body.NameAr)) throw new EpmsProblemException(422, "name_required");
        if (body.RestartFrom is not (RestartFrom.First or RestartFrom.ReturningStep)) throw new EpmsProblemException(422, "restart_from_invalid");
        if (body.Graph.All().Count() > 60) throw new EpmsProblemException(422, "graph_too_large");
        await uow.ExecuteAsync(async c =>
        {
            var t = await db.Templates.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException("workflow_not_found");
            t.NameEn = body.NameEn.Trim(); t.NameAr = body.NameAr.Trim();
            if (body.Priority is { } p) t.Priority = Math.Clamp(p, 1, 1000);
            t.DraftGraph = body.Graph.ToJson();
            t.DraftSelector = body.Selector.ToJson();
            t.DraftRestartFrom = body.RestartFrom;
            t.DraftFastTrack = body.FastTrack;
            t.DraftFastTrackExec = body.FastTrackExec is null ? null : JsonSerializer.Serialize(body.FastTrackExec, WfGraph.Json);
            t.DraftDirty = true;
            t.UpdatedAt = clock.UtcNow; t.UpdatedBy = Me();
            audit.Record("wf.template.draft_saved", "wf.template", t.Key, null, new { nodes = body.Graph.All().Count() });
        }, ct);
        return await GetDraftAsync(id, ct);
    }

    public async Task<IReadOnlyList<GraphError>> ValidateAsync(WfGraph graph, WfNode? fastTrackExec, CancellationToken ct)
    {
        var keys = (await OptionsAsync(ct)).Fields.Select(f => f.Key).ToList();
        var errors = GraphRules.Validate(graph, keys).ToList();
        if (fastTrackExec is not null)
            errors.AddRange(GraphRules.Validate(new WfGraph([fastTrackExec with { Id = "fast_track_exec" }]), keys).Where(e => e.Code != "duplicate_id"));
        return errors;
    }

    /// <summary>Validates the draft and freezes it as the next immutable version; in-flight instances keep theirs (WF-11). 422 graph_invalid lists the errors.</summary>
    public async Task<TemplateDraft> PublishAsync(Guid id, CancellationToken ct)
    {
        Require();
        var draft = await GetDraftAsync(id, ct);
        // Publishing an unchanged draft would only add an identical version to the history.
        if (draft.CurrentVersion > 0 && !draft.DraftDirty) throw new EpmsProblemException(409, "nothing_to_publish");
        var errors = await ValidateAsync(draft.Graph, draft.FastTrackExec, ct);
        if (errors.Count > 0)
            throw new EpmsProblemException(422, "graph_invalid", errors.GroupBy(e => e.NodeId ?? "_").ToDictionary(g => g.Key, g => g.Select(e => e.Code).Distinct().ToArray()));
        await uow.ExecuteAsync(async c =>
        {
            var t = await db.Templates.FirstAsync(x => x.Id == id, c);
            var v = new TemplateVersion
            {
                Id = Guid.CreateVersion7(), TemplateId = t.Id, Version = t.CurrentVersion + 1, NameEn = t.NameEn, NameAr = t.NameAr, Graph = t.DraftGraph,
                Selector = t.DraftSelector, RestartFrom = t.DraftRestartFrom, FastTrack = t.DraftFastTrack, FastTrackExec = t.DraftFastTrackExec,
                PublishedAt = clock.UtcNow, PublishedBy = Me(),
            };
            db.TemplateVersions.Add(v);
            t.CurrentVersion = v.Version;
            t.Status = TemplateStatuses.Active;
            t.DraftDirty = false;
            t.UpdatedAt = v.PublishedAt; t.UpdatedBy = Me();
            audit.Record("wf.template.published", "wf.template", t.Key, null, new { version = v.Version, inFlightOnPrevious = draft.InFlightOnCurrent });
            outbox.Publish(new TemplateChanged(t.Id, v.Id, v.Version));
            // ADM-10 (G-M02-2): the published version shows in the configuration history; the template's own versions stay the source of truth.
            if (history.LastOrDefault() is { } h)
                await h.RecordAsync(IConfigHistoryRecorder.WorkflowArea, t.Key, new
                {
                    t.Key, v.NameEn, v.NameAr, v.Version, graph = JsonNode.Parse(v.Graph), selector = JsonNode.Parse(v.Selector), v.RestartFrom, v.FastTrack,
                }, $"Workflow {v.NameEn} v{v.Version} published", $"نُشر سير العمل {v.NameAr} الإصدار {v.Version}", c);
        }, ct);
        return await GetDraftAsync(id, ct);
    }

    /// <summary>
    /// Dry run of the draft against a sample document (its current draft or version in review, else facts typed in): resolved people per step
    /// and the estimate in working days on the tenant calendar (stages run one after another; a stage takes its longest unit's SLA).
    /// </summary>
    public async Task<SimulationResult> SimulateAsync(Guid id, SimulateRequest body, CancellationToken ct)
    {
        Require();
        var draft = await GetDraftAsync(id, ct);
        var facts = await SampleFactsAsync(body, ct);
        return await SimulateGraphAsync(draft.Id, draft.Graph, body.FastTrack && !draft.FastTrack ? ExecOf(draft.FastTrackExec) : null, facts, ct);
    }

    private static WfNode ExecOf(WfNode? node) => node is null
        ? ApprovalEngine.FastTrackExec(new TemplateVersion())
        : node with { Id = "fast_track_exec" };

    internal async Task<SimulationResult> SimulateGraphAsync(Guid templateId, WfGraph graph, WfNode? exec, SubjectFacts facts, CancellationToken ct)
    {
        await calendar.GetAsync(ct);
        var today = calendar.Today;
        var plan = Planner.Plan(graph, facts, exec);
        var steps = new List<SimulatedStep>();
        var ids = new List<(SimulatedUnit Unit, Resolution Res)>();
        foreach (var s in plan.Stages)
        {
            var units = new List<SimulatedUnit>();
            foreach (var u in s.Units)
            {
                var res = u.Assignee is { IsComplete: true } ? await resolver.ResolveAsync(u, facts, facts.ConflictedUserIds, templateId, today, ct)
                    : new Resolution([], false, true, []);
                var people = await users.GetManyAsync(res.Assignees.Select(a => a.UserId).ToList(), ct);
                units.Add(new SimulatedUnit(u.Id, u.NameEn, u.NameAr, u.SlaDays, res.Assignees.Select(a =>
                {
                    var p = people.FirstOrDefault(x => x.Id == a.UserId);
                    return new SimulatedPerson(a.UserId, p?.NameEn ?? "", p?.NameAr, a.DelegatedFrom, a.Source);
                }).ToList(), res.Unassignable));
            }
            steps.Add(new SimulatedStep(s.NodeId, s.Kind, s.NameEn, s.NameAr, s.Rule, s.QuorumN, s.Units.Count == 0 ? 0 : s.Units.Max(u => u.SlaDays), units));
        }
        var total = steps.Sum(s => s.SlaDays);
        return new SimulationResult(facts.DisplayId, facts.TitleEn, facts.TitleAr, steps,
            plan.Conditions.Select(c => new SimulatedCondition(c.NodeId, c.NameEn, c.NameAr, c.Outcome)).ToList(), total,
            SlaMath.AddWorkingDays(today, total, calendar.IsWorkingDay));
    }

    private async Task<SubjectFacts> SampleFactsAsync(SimulateRequest body, CancellationToken ct)
    {
        var subject = subjects.First(s => s.Kind == SubjectKinds.DocumentVersion);
        SubjectFacts? facts = null;
        if (body.VersionId is { } vid) facts = await subject.GetFactsAsync(vid, ct);
        else if (!string.IsNullOrWhiteSpace(body.DocumentCode) && await docs.GetByCodeAsync(body.DocumentCode.Trim(), ct) is { } d)
        {
            var versionId = await DocumentVersionIdAsync(d.Id, ct);
            facts = versionId is { } v ? await subject.GetFactsAsync(v, ct) : null;
            facts ??= new SubjectFacts(SubjectKinds.DocumentVersion, Guid.Empty, d.Code, d.Title("en"), d.Title("ar"), "", d.OwnerId, [d.OwnerId], d.TypeCode,
                body.ChangeClass ?? "major", d.Classification, d.DepartmentCode, d.OwnerId, null, null, new Dictionary<string, string>());
        }
        if (facts is null) throw new NotFoundException("sample_not_found");
        return facts with
        {
            Classification = body.Classification ?? facts.Classification,
            ChangeClass = body.ChangeClass ?? facts.ChangeClass,
        };
    }

    /// <summary>The document's open draft or version in review (simulate then uses its real change class and editors).</summary>
    private async Task<Guid?> DocumentVersionIdAsync(Guid documentId, CancellationToken ct) =>
        (await versions.ListAsync(documentId, ct)).FirstOrDefault(v => v.Status is "draft" or "in_review")?.Id;

    private async Task<string> UniqueKeyAsync(string baseKey, CancellationToken ct)
    {
        var key = baseKey;
        for (var i = 2; await db.Templates.AnyAsync(t => t.Key == key, ct); i++) key = $"{baseKey}-{i}";
        return key;
    }

    internal static string Slug(string s)
    {
        var chars = s.Trim().ToLowerInvariant().Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '-').ToArray();
        var slug = string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        return slug.Length == 0 ? "workflow" : slug.Length > 40 ? slug[..40] : slug;
    }
}
