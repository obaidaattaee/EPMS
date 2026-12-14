using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Exc.Contracts;
using Epms.Modules.Exc.Domain;
using Epms.Modules.Exc.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Workflow.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Exc.Application;

public sealed record ExceptionRequest(Guid? DocumentId, string? DocumentCode, List<string>? ClauseKeys, string? TitleEn, string? TitleAr, string? Justification,
    string? ScopeText, List<string>? ScopeSystems, List<string>? CompensatingControls, int? Likelihood, int? Impact, DateOnly? StartDate, int? Months,
    bool? Submit);
public sealed record RenewRequest(int? Months, string? Justification);
public sealed record ReasonRequest(string? Reason);

/// <summary>
/// Requests, submission, renewal, close and revoke (M14 §5–6). Every command runs in one unit of work: rows, timeline, audit, outbox events,
/// notifications and the M08 instance commit together. Status changes only through <see cref="ExceptionStateMachine"/>.
/// </summary>
internal sealed class ExceptionCommands(ExcDbContext db, IUnitOfWork uow, ExcAccess access, IDocumentCatalogue docs, IVersionQueries versions,
    IClauseReader clauses, IUserDirectory users, IApprovalEngine engine, ISeparationOfDuties sod, ITenantCalendar calendar, IClock clock,
    IAuditWriter audit, IOutbox outbox, ExcNotifier notify, SettingsReader settings, ExceptionEffects effects) : IExceptionService
{
    /// <summary>The independent step added when the manager would approve alone (BR-09): Compliance.</summary>
    public const string IndependentUnit = "CMP";
    public const int MaxText = 4000, MaxTitle = 200, MaxTags = 20, MaxTag = 200;

    public async Task<ExceptionSummary> CreateAsync(ExceptionCreate r, CancellationToken ct)
    {
        var e = await CreateCoreAsync(new ExceptionRequest(r.DocumentId, null, [.. r.ClauseKeys], r.TitleEn, r.TitleAr, r.Justification, r.ScopeText,
            r.ScopeSystems?.ToList(), r.CompensatingControls?.ToList(), r.Likelihood, r.Impact, r.StartDate, r.Months, r.Submit), ct);
        return await SummaryAsync(e, ct);
    }

    public Task<ExceptionRecord> CreateCoreAsync(ExceptionRequest r, CancellationToken ct)
    {
        if (!access.CanRequest) throw new ForbiddenException();
        var me = access.Me;
        return uow.ExecuteAsync(async c =>
        {
            var doc = await VisibleDocumentAsync(r.DocumentId, r.DocumentCode, c);
            var valid = await ValidateAsync(doc, r, partial: false, c);
            var now = clock.UtcNow;
            var requester = await users.GetAsync(me, c);
            var e = new ExceptionRecord
            {
                Id = Guid.CreateVersion7(), Code = await Codes.NextAsync(db, c), CreatedAt = now, Status = ExceptionStatuses.Draft,
                RequesterId = me, RequesterUnitCode = requester?.OrgUnitCode,
            };
            Apply(e, doc, valid, r);
            db.Exceptions.Add(e);
            AddClauses(e, valid.Clauses);
            Timeline.Add(db, e, EventTypes.Created, me, now);
            await db.SaveChangesAsync(c);
            audit.Record("exception.created", "exception", e.Code, null, new { e.DocumentCode, e.Likelihood, e.Impact });
            if (r.Submit ?? true) await SubmitCoreAsync(e, doc, c);
            return e;
        }, ct);
    }

    public Task<ExceptionRecord> PatchAsync(Guid id, ExceptionRequest r, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            var e = await LoadAsync(id, c);
            if (e.RequesterId != access.Me) throw new NotFoundException("exception_not_found");
            if (e.Status != ExceptionStatuses.Draft) throw new ConflictException("invalid_transition");
            var doc = await VisibleDocumentAsync(r.DocumentId ?? e.DocumentId, null, c);
            var merged = r with
            {
                ClauseKeys = r.ClauseKeys ?? (await db.Clauses.Where(x => x.ExceptionId == e.Id).OrderBy(x => x.Ord).Select(x => x.StableKey).ToListAsync(c)),
                TitleEn = r.TitleEn ?? e.TitleEn, TitleAr = r.TitleAr ?? e.TitleAr, Justification = r.Justification ?? e.Justification,
                ScopeText = r.ScopeText ?? e.ScopeText, ScopeSystems = r.ScopeSystems ?? [.. e.ScopeSystems],
                CompensatingControls = r.CompensatingControls ?? [.. e.CompensatingControls], Likelihood = r.Likelihood ?? e.Likelihood,
                Impact = r.Impact ?? e.Impact, StartDate = r.StartDate ?? e.StartDate, Months = r.Months ?? e.RequestedMonths,
            };
            var valid = await ValidateAsync(doc, merged, partial: false, c);
            Apply(e, doc, valid, merged);
            e.Version++;
            db.Clauses.RemoveRange(await db.Clauses.Where(x => x.ExceptionId == e.Id).ToListAsync(c));
            await db.SaveChangesAsync(c);
            AddClauses(e, valid.Clauses);
            Timeline.Add(db, e, EventTypes.Updated, access.Me, clock.UtcNow);
            await db.SaveChangesAsync(c);
            if (r.Submit == true) await SubmitCoreAsync(e, doc, c);
            return e;
        }, ct);

    public Task<ExceptionRecord> SubmitAsync(Guid id, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            var e = await LoadAsync(id, c);
            if (e.RequesterId != access.Me) throw new NotFoundException("exception_not_found");
            var doc = await VisibleDocumentAsync(e.DocumentId, null, c);
            if (doc.Status != DocumentStatuses.Published) throw new EpmsProblemException(422, "document_not_published");
            await SubmitCoreAsync(e, doc, c);
            return e;
        }, ct);

    /// <summary>Draft → Pending and the M08 instance: routing rule → template, SoD adjustment (BR-09), then start.</summary>
    private async Task SubmitCoreAsync(ExceptionRecord e, DocumentInfo doc, CancellationToken ct)
    {
        var now = clock.UtcNow;
        e.MoveTo(ExceptionStatuses.Pending, now);
        e.SubmittedAt = now;
        await db.SaveChangesAsync(ct);
        var template = await RoutingRules.PickAsync(db, e.DocumentTypeCode, e.Level, ct);
        var preview = await engine.PreviewAsync(SubjectKinds.Exception, e.Id, template, ct);
        var manager = (await users.GetAsync(e.RequesterId, ct))?.ManagerId;
        var adjust = SodAdjustment.Needed(await sod.PolicyEnabledAsync(ct), manager, preview.Select(s => (IReadOnlyList<Guid>)s.People).ToList());
        e.SodAdjusted = adjust;
        var started = await engine.StartAsync(SubjectKinds.Exception, e.Id, new StartOptions(TemplateId: template, IndependentUnit: adjust ? IndependentUnit : null), ct);
        e.WorkflowInstanceId = started.InstanceId;
        e.WorkflowTemplateId = template;
        Timeline.Add(db, e, EventTypes.Submitted, access.MeOrNull, now, new { riskLevel = e.Level, riskScore = e.Score });
        Timeline.Add(db, e, EventTypes.Routed, null, now, new { template = started.TemplateName, assignees = started.FirstAssignees });
        if (adjust) Timeline.Add(db, e, EventTypes.SodAdjusted, null, now, new { manager, added = IndependentUnit });
        await db.SaveChangesAsync(ct);
        audit.Record("exception.submitted", "exception", e.Code, null, new { e.DocumentCode, riskLevel = e.Level, riskScore = e.Score, sod_adjusted = adjust, template });
        outbox.Publish(new ExceptionSubmitted(e.Id, e.Code, e.DocumentId, e.RequesterId, e.Level, e.RenewalOf));
        if (e.DocumentOwnerId != e.RequesterId)
        {
            var requester = await users.GetAsync(e.RequesterId, ct);
            await notify.RaiseAsync("exception.submitted", [e.DocumentOwnerId], e, doc.Title("en"), doc.TitleAr, $"exc:{e.Id:N}:submitted",
                lang => new() { ["requester.name"] = requester?.DisplayName(lang) ?? "" }, ct);
        }
    }

    /// <summary>EXC-05: a renewal is a new record (renewal_of) with a fresh workflow; the original stays Approved until it is decided.</summary>
    public Task<ExceptionRecord> RenewAsync(Guid id, RenewRequest r, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            var original = await LoadAsync(id, c);
            var me = access.Me;
            if (original.RequesterId != me && !access.CanManage) throw new ForbiddenException();
            if (!access.CanRequest) throw new ForbiddenException();
            var s = await settings.GetAsync(c);
            if (!s.AllowRenewal) throw new EpmsProblemException(422, "renewal_disabled");
            var window = s.ExpiryReminderDays.DefaultIfEmpty(ExceptionPeriod.DefaultReminderDays[0]).Max();
            if (!ExceptionStateMachine.CanRenew(original.Status, original.ExpiryDate, calendar.Today, window))
                throw new ConflictException("renewal_not_allowed");
            if (await db.Exceptions.AnyAsync(x => x.RenewalOf == original.Id && (x.Status == ExceptionStatuses.Draft || x.Status == ExceptionStatuses.Pending), c))
                throw new ConflictException("renewal_already_pending");
            var doc = await docs.GetAsync(original.DocumentId, c) ?? throw new NotFoundException("document_not_found");
            if (doc.Status != DocumentStatuses.Published) throw new EpmsProblemException(422, "document_not_published");
            var months = r.Months ?? original.RequestedMonths;
            if (months < 1) throw new ValidationFailedException(new Dictionary<string, string[]> { ["months"] = ["required"] });
            if (months > s.MaxMonths) throw new EpmsProblemException(400, "exception_duration_exceeds_max");
            var start = original.Status == ExceptionStatuses.Expired
                ? DateOnly.FromDayNumber(Math.Max(ExceptionPeriod.RenewalStart(original.ExpiryDate).DayNumber, calendar.Today.DayNumber))
                : ExceptionPeriod.RenewalStart(original.ExpiryDate);
            var now = clock.UtcNow;
            var requester = await users.GetAsync(original.RequesterId, c);
            var renewal = new ExceptionRecord
            {
                Id = Guid.CreateVersion7(), Code = await Codes.NextAsync(db, c), CreatedAt = now, Status = ExceptionStatuses.Draft,
                RequesterId = original.RequesterId, RequesterUnitCode = requester?.OrgUnitCode ?? original.RequesterUnitCode, RenewalOf = original.Id,
                DocumentId = original.DocumentId, DocumentCode = doc.Code, DocumentTypeCode = doc.TypeCode, DocumentOwnerId = doc.OwnerId,
                DocumentVersionId = (await versions.GetPublishedAsync(doc.Id, c))?.Id ?? original.DocumentVersionId,
                TitleEn = original.TitleEn, TitleAr = original.TitleAr,
                Justification = string.IsNullOrWhiteSpace(r.Justification) ? original.Justification : Clip(r.Justification, MaxText)!,
                ScopeText = original.ScopeText, ScopeUnits = original.ScopeUnits, ScopeUsers = original.ScopeUsers, ScopeSystems = original.ScopeSystems,
                Likelihood = original.Likelihood, Impact = original.Impact, CompensatingControls = original.CompensatingControls,
                StartDate = start, RequestedMonths = (short)months, ExpiryDate = ExceptionPeriod.Expiry(start, months),
            };
            db.Exceptions.Add(renewal);
            foreach (var cl in await db.Clauses.AsNoTracking().Where(x => x.ExceptionId == original.Id).ToListAsync(c))
                db.Clauses.Add(new ExceptionClause { ExceptionId = renewal.Id, StableKey = cl.StableKey, ClauseNumber = cl.ClauseNumber, Ord = cl.Ord });
            Timeline.Add(db, renewal, EventTypes.Created, me, now, new { renewalOf = original.Code });
            Timeline.Add(db, original, EventTypes.RenewalRequested, me, now, new { renewal = renewal.Code, months });
            await db.SaveChangesAsync(c);
            audit.Record("exception.renewal_requested", "exception", original.Code, null, new { renewal = renewal.Code, months });
            outbox.Publish(new ExceptionRenewalRequested(original.Id, original.Code, renewal.Id, renewal.Code));
            await SubmitCoreAsync(renewal, doc, c);
            return renewal;
        }, ct);

    /// <summary>Closes an exception: Expired → remediated, Approved → closed early, Draft/Pending → withdrawn (its workflow is cancelled).</summary>
    public Task<ExceptionRecord> CloseAsync(Guid id, ReasonRequest r, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            var e = await LoadAsync(id, c);
            var me = access.Me;
            var isRequester = e.RequesterId == me;
            if (!access.CanManage && !isRequester) throw new ForbiddenException();
            if (!ExceptionStateMachine.CanMove(e.Status, ExceptionStatuses.Closed)) throw new ConflictException("invalid_transition");
            var note = Clip(r.Reason, 2000);
            if (e.Status is ExceptionStatuses.Approved or ExceptionStatuses.Expired && string.IsNullOrWhiteSpace(note))
                throw new ValidationFailedException(new Dictionary<string, string[]> { ["reason"] = ["required"] });
            var reason = e.Status switch
            {
                ExceptionStatuses.Expired => CloseReasons.Remediated,
                ExceptionStatuses.Approved => CloseReasons.ClosedEarly,
                _ => CloseReasons.Withdrawn,
            };
            await CloseCoreAsync(e, reason, note, me, c);
            return e;
        }, ct);

    /// <summary>§6.5 Approved → Revoked (exc.revoke), with a reason; the requester and the document owner are told.</summary>
    public Task<ExceptionRecord> RevokeAsync(Guid id, ReasonRequest r, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            if (!access.CanRevoke) throw new ForbiddenException();
            var e = await LoadAsync(id, c);
            if (!ExceptionStateMachine.CanMove(e.Status, ExceptionStatuses.Revoked)) throw new ConflictException("invalid_transition");
            var reason = Clip(r.Reason, 2000);
            if (string.IsNullOrWhiteSpace(reason)) throw new ValidationFailedException(new Dictionary<string, string[]> { ["reason"] = ["required"] });
            var now = clock.UtcNow;
            e.MoveTo(ExceptionStatuses.Revoked, now);
            e.RevokedReason = reason;
            Timeline.Add(db, e, EventTypes.Revoked, access.Me, now, new { reason });
            await db.SaveChangesAsync(c);
            audit.Record("exception.revoked", "exception", e.Code, new { status = ExceptionStatuses.Approved }, new { status = e.Status, reason });
            outbox.Publish(new ExceptionRevoked(e.Id, e.Code, e.DocumentId, reason!));
            await effects.NotifyDecidedAsync(e, "revoked", c);
            return e;
        }, ct);

    /// <summary>Shared by close and BR-22: closed first, then the open workflow (if any) is cancelled; the engine's OnEnded callback then
    /// finds nothing left to do.</summary>
    internal async Task CloseCoreAsync(ExceptionRecord e, string reason, string? note, Guid? actor, CancellationToken ct)
    {
        var before = e.Status;
        await effects.CloseAsync(e, reason, note, actor, ct);
        if (before == ExceptionStatuses.Pending && e.WorkflowInstanceId is { } wf) await engine.CancelForSubjectAsync(wf, reason, ct);
    }

    // ── Validation ─────────────────────────────────────────────────────────────────────────────────────────────────

    internal sealed record Valid(IReadOnlyList<VersionClause> Clauses, Guid? VersionId, int Months, DateOnly Start, int Likelihood, int Impact);

    private async Task<DocumentInfo> VisibleDocumentAsync(Guid? id, string? code, CancellationToken ct)
    {
        Guid? docId = id;
        if (docId is null && !string.IsNullOrWhiteSpace(code)) docId = (await docs.GetByCodeAsync(code.Trim(), ct))?.Id;
        if (docId is null) throw new ValidationFailedException(new Dictionary<string, string[]> { ["documentId"] = ["required"] });
        // BR-11: a Restricted document the requester can't see is "not found".
        return await docs.GetForUserAsync(docId.Value, ct) ?? throw new NotFoundException("document_not_found");
    }

    private async Task<Valid> ValidateAsync(DocumentInfo doc, ExceptionRequest r, bool partial, CancellationToken ct)
    {
        if (doc.Status != DocumentStatuses.Published) throw new EpmsProblemException(422, "document_not_published");
        var errors = new Dictionary<string, string[]>();
        var published = await versions.GetPublishedAsync(doc.Id, ct);
        var all = published is null ? [] : await clauses.GetClausesAsync(published.Id, doc.MasterLanguage, ct);
        var keys = (r.ClauseKeys ?? []).Where(k => !string.IsNullOrWhiteSpace(k)).Distinct().ToList();
        var picked = keys.Select(k => all.FirstOrDefault(c => c.StableKey == k || c.Number == k)).ToList();
        if (keys.Count == 0) errors["clauseKeys"] = ["required"];
        else if (picked.Any(p => p is null)) errors["clauseKeys"] = ["unknown"];
        if (string.IsNullOrWhiteSpace(r.TitleEn) && string.IsNullOrWhiteSpace(r.TitleAr)) errors["title"] = ["required"];
        if ((r.TitleEn?.Length ?? 0) > MaxTitle || (r.TitleAr?.Length ?? 0) > MaxTitle) errors["title"] = [$"max {MaxTitle}"];
        if (string.IsNullOrWhiteSpace(r.Justification)) errors["justification"] = ["required"];
        else if (r.Justification.Length > MaxText) errors["justification"] = [$"max {MaxText}"];
        if (r.Likelihood is not (>= 1 and <= 5)) errors["likelihood"] = ["1-5"];
        if (r.Impact is not (>= 1 and <= 5)) errors["impact"] = ["1-5"];
        if (r.StartDate is null) errors["startDate"] = ["required"];
        if (r.Months is null or < 1) errors["months"] = ["required"];
        if ((r.CompensatingControls?.Count ?? 0) > MaxTags || (r.CompensatingControls?.Any(t => t.Length > MaxTag) ?? false)) errors["compensatingControls"] = ["max"];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        // EXC-04: expiry is mandatory and capped.
        var max = (await settings.GetAsync(ct)).MaxMonths;
        if (r.Months > max) throw new EpmsProblemException(400, "exception_duration_exceeds_max");
        return new Valid(picked.Select(p => p!).GroupBy(p => p.StableKey).Select(g => g.First()).ToList(), published?.Id, r.Months!.Value, r.StartDate!.Value,
            r.Likelihood!.Value, r.Impact!.Value);
    }

    private static void Apply(ExceptionRecord e, DocumentInfo doc, Valid v, ExceptionRequest r)
    {
        e.DocumentId = doc.Id; e.DocumentCode = doc.Code; e.DocumentTypeCode = doc.TypeCode; e.DocumentOwnerId = doc.OwnerId; e.DocumentVersionId = v.VersionId;
        e.TitleEn = Clip(r.TitleEn, MaxTitle); e.TitleAr = Clip(r.TitleAr, MaxTitle); e.Justification = r.Justification!.Trim();
        e.ScopeText = Clip(r.ScopeText, 1000);
        e.ScopeSystems = Tags(r.ScopeSystems);
        e.CompensatingControls = Tags(r.CompensatingControls);
        e.Likelihood = (short)v.Likelihood; e.Impact = (short)v.Impact;
        e.StartDate = v.Start; e.RequestedMonths = (short)v.Months; e.ExpiryDate = ExceptionPeriod.Expiry(v.Start, v.Months);
    }

    private void AddClauses(ExceptionRecord e, IReadOnlyList<VersionClause> picked)
    {
        var i = 0;
        foreach (var c in picked) db.Clauses.Add(new ExceptionClause { ExceptionId = e.Id, StableKey = c.StableKey, ClauseNumber = c.Number, Ord = i++ });
    }

    internal static string[] Tags(IEnumerable<string>? xs) =>
        (xs ?? []).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxTags).ToArray();

    internal static string? Clip(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length > max ? s.Trim()[..max] : s.Trim();

    private async Task<ExceptionRecord> LoadAsync(Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlRawAsync("SELECT 1 FROM exc.exception WHERE id = {0} FOR UPDATE", [id], ct);
        return await db.Exceptions.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("exception_not_found");
    }

    private async Task<ExceptionSummary> SummaryAsync(ExceptionRecord e, CancellationToken ct)
    {
        var numbers = await db.Clauses.AsNoTracking().Where(c => c.ExceptionId == e.Id).OrderBy(c => c.Ord).Select(c => c.ClauseNumber).ToListAsync(ct);
        return ExceptionQueries.ToSummary(e, numbers);
    }
}
