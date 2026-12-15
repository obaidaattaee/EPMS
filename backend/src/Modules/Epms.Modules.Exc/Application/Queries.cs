using System.Globalization;
using System.Text;
using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Exc.Contracts;
using Epms.Modules.Exc.Domain;
using Epms.Modules.Exc.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Workflow.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Exc.Application;

public sealed record ExcPerson(Guid Id, string NameEn, string? NameAr, string Initials, string AvatarColor, string? JobTitleEn, string? JobTitleAr);
public sealed record ExcRow(Guid Id, string Code, string? TitleEn, string? TitleAr, string DocumentCode, string? DocumentTitleEn, string? DocumentTitleAr,
    IReadOnlyList<string> Clauses, ExcPerson? Requester, string? Department, string? DepartmentEn, string? DepartmentAr, int Likelihood, int Impact,
    int RiskScore, string RiskLevel, DateOnly StartDate, DateOnly ExpiryDate, int DaysLeft, string Status, IReadOnlyList<string> CompensatingControls,
    string? RenewalOfCode, DateTimeOffset CreatedAt);
public sealed record ExcPage(IReadOnlyList<ExcRow> Items, int Total, string? NextCursor);
public sealed record ExcEventView(string Type, ExcPerson? Actor, DateTimeOffset At, JsonElement Data);
public sealed record ExcRouteTask(Guid TaskId, string Code, ExcPerson? Assignee, ExcPerson? DelegatedFrom, string Status, string? Decision, DateTimeOffset? DueAt,
    DateTimeOffset? DecidedAt);
public sealed record ExcRouteStep(string NodeId, string NameEn, string NameAr, string Status, IReadOnlyList<ExcRouteTask> Tasks);
public sealed record ExcClauseView(string StableKey, string Number);
public sealed record ExcActions(bool CanDecide, Guid? MyTaskId, bool CanEdit, bool CanSubmit, bool CanRenew, bool CanClose, bool CanRevoke, bool ReadOnly);
public sealed record ExcDetail(ExcRow Row, string Justification, string? ScopeText, IReadOnlyList<string> ScopeSystems, IReadOnlyList<ExcClauseView> ClauseList,
    Guid DocumentId, ExcPerson? DocumentOwner, string? WorkflowName, string? WorkflowNameAr, bool SodAdjusted, bool SodPolicyOn, string? ClosedReason, string? CloseNote,
    string? RevokedReason, DateTimeOffset? DecidedAt, string? RenewalCode, string? RenewalStatus, IReadOnlyList<ExcRouteStep> Route,
    IReadOnlyList<ExcEventView> Events, ExcActions Actions, int RequestedMonths, bool Imported, string? ApproverEvidence,
    IReadOnlyList<ExcAttachmentView> Attachments, bool CanAttach);

/// <summary>Register, my requests, KPIs, matrix, detail and export (EXC-03, EXC-06, EXC-07). Scope: exc.view all, else own (SDC-05).</summary>
internal sealed class ExceptionQueries(ExcDbContext db, ExcAccess access, IUserDirectory users, IDocumentCatalogue docs, IApprovalReader reader,
    ITenantCalendar calendar, ISeparationOfDuties sod, IAuditWriter audit, IUnitOfWork uow, SettingsReader settings, ExceptionAttachments attachments) : IExceptionQuery
{
    public const int PageSize = 25, MaxPage = 200;

    private IQueryable<ExceptionRecord> Visible()
    {
        var q = db.Exceptions.AsNoTracking();
        if (access.SeesAll) return q;
        var me = access.Me;
        return q.Where(e => e.RequesterId == me);
    }

    private static IQueryable<ExceptionRecord> Filter(IQueryable<ExceptionRecord> q, ExceptionFilter f)
    {
        if (!string.IsNullOrWhiteSpace(f.Status))
        {
            var statuses = f.Status.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            q = q.Where(e => statuses.Contains(e.Status));
        }
        if (!string.IsNullOrWhiteSpace(f.Risk))
        {
            var levels = f.Risk.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            q = q.Where(e => levels.Contains(e.RiskLevel));
        }
        if (f.Likelihood is { } l) q = q.Where(e => e.Likelihood == l);
        if (f.Impact is { } i) q = q.Where(e => e.Impact == i);
        if (!string.IsNullOrWhiteSpace(f.Document)) q = q.Where(e => e.DocumentCode == f.Document.Trim());
        if (!string.IsNullOrWhiteSpace(f.Department)) q = q.Where(e => e.RequesterUnitCode == f.Department.Trim());
        if (f.Requester is { } r) q = q.Where(e => e.RequesterId == r);
        if (!string.IsNullOrWhiteSpace(f.Query))
        {
            var term = $"%{f.Query.Trim()}%";
            q = q.Where(e => EF.Functions.ILike(e.Code, term) || EF.Functions.ILike(e.TitleEn ?? "", term) || EF.Functions.ILike(e.TitleAr ?? "", term)
                || EF.Functions.ILike(e.DocumentCode, term));
        }
        return q;
    }

    public async Task<ExcPage> RegisterAsync(ExceptionFilter f, string? cursor, int? limit, CancellationToken ct)
    {
        var q = Filter(Visible(), f);
        var total = await q.CountAsync(ct);
        var skip = int.TryParse(cursor, out var c) && c > 0 ? c : 0;
        var take = Math.Clamp(limit ?? PageSize, 1, MaxPage);
        var page = await q.OrderByDescending(e => e.RiskScore).ThenBy(e => e.ExpiryDate).ThenBy(e => e.Code).Skip(skip).Take(take).ToListAsync(ct);
        var rows = await RowsAsync(page, ct);
        return new ExcPage(rows, total, skip + take < total ? (skip + take).ToString(CultureInfo.InvariantCulture) : null);
    }

    public async Task<IReadOnlyList<ExcRow>> MineAsync(CancellationToken ct)
    {
        if (!access.CanRequest) throw new ForbiddenException();
        var me = access.Me;
        var list = await db.Exceptions.AsNoTracking().Where(e => e.RequesterId == me).OrderByDescending(e => e.CreatedAt).ToListAsync(ct);
        return await RowsAsync(list, ct);
    }

    public async Task<ExceptionKpis> KpisAsync(CancellationToken ct)
    {
        var today = calendar.Today;
        var soon = today.AddDays(ExceptionPeriod.ExpiringKpiDays);
        var q = Visible();
        var counts = await q.GroupBy(e => e.Status).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        int N(string s) => counts.FirstOrDefault(x => x.Key == s)?.N ?? 0;
        var expiring = await q.CountAsync(e => e.Status == ExceptionStatuses.Approved && e.ExpiryDate >= today && e.ExpiryDate <= soon, ct);
        // Sparkline: 11 month-end snapshots, then today.
        var months = await db.Snapshots.AsNoTracking().OrderByDescending(s => s.Month).Take(11).OrderBy(s => s.Month).Select(s => s.Active).ToListAsync(ct);
        return new ExceptionKpis(N(ExceptionStatuses.Approved), N(ExceptionStatuses.Pending), expiring, N(ExceptionStatuses.Expired),
            access.SeesAll ? [.. months, N(ExceptionStatuses.Approved)] : []);
    }

    public async Task<IReadOnlyList<RiskCell>> CountByRiskCellAsync(CancellationToken ct)
    {
        var cells = await Visible().Where(e => e.Status == ExceptionStatuses.Approved || e.Status == ExceptionStatuses.Pending)
            .GroupBy(e => new { e.Likelihood, e.Impact }).Select(g => new { g.Key.Likelihood, g.Key.Impact, N = g.Count() }).ToListAsync(ct);
        return [.. from l in Enumerable.Range(1, 5) from i in Enumerable.Range(1, 5)
                   select new RiskCell(l, i, cells.FirstOrDefault(x => x.Likelihood == l && x.Impact == i)?.N ?? 0)];
    }

    public async Task<IReadOnlyList<ExceptionSummary>> ListAsync(ExceptionFilter filter, CancellationToken ct)
    {
        var list = await Filter(Visible(), filter).OrderByDescending(e => e.RiskScore).ThenBy(e => e.Code).ToListAsync(ct);
        var clauses = await ClausesAsync(list.Select(e => e.Id).ToList(), ct);
        return list.Select(e => ToSummary(e, clauses.GetValueOrDefault(e.Id) ?? [])).ToList();
    }

    public async Task<ExceptionSummary?> GetAsync(Guid id, CancellationToken ct)
    {
        var e = await Visible().FirstOrDefaultAsync(x => x.Id == id, ct);
        return e is null ? null : ToSummary(e, (await ClausesAsync([e.Id], ct)).GetValueOrDefault(e.Id) ?? []);
    }

    internal static ExceptionSummary ToSummary(ExceptionRecord e, IReadOnlyList<string> clauses) =>
        new(e.Id, e.Code, e.Title("en"), e.TitleAr, e.DocumentId, e.DocumentCode, clauses, e.RequesterId, e.RequesterUnitCode, e.Likelihood, e.Impact,
            e.Score, e.Level, e.StartDate, e.ExpiryDate, e.Status, e.RenewalOf, e.CreatedAt);

    // ── Detail ──────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The requester, anyone on its workflow, the document owner and exc.view holders; anyone else gets 404.</summary>
    public async Task<ExcDetail> DetailAsync(string codeOrId, CancellationToken ct)
    {
        var e = await db.Exceptions.AsNoTracking().FirstOrDefaultAsync(x => x.Code == codeOrId || x.Id.ToString() == codeOrId, ct)
            ?? throw new NotFoundException("exception_not_found");
        var me = access.Me;
        var route = e.WorkflowInstanceId is { } wf ? await reader.RouteAsync(wf, ct) : [];
        var onRoute = route.Any(s => s.Tasks.Any(t => t.AssigneeId == me || t.DelegatedFrom == me));
        if (!access.SeesAll && e.RequesterId != me && e.DocumentOwnerId != me && !onRoute) throw new NotFoundException("exception_not_found");

        var row = (await RowsAsync([e], ct))[0];
        var people = (await users.GetManyAsync(route.SelectMany(s => s.Tasks).SelectMany(t => new[] { (Guid?)t.AssigneeId, t.DelegatedFrom })
            .Where(x => x is not null).Select(x => x!.Value).Append(e.DocumentOwnerId).Distinct().ToList(), ct)).ToDictionary(u => u.Id);
        var events = await db.Events.AsNoTracking().Where(x => x.ExceptionId == e.Id).OrderBy(x => x.At).ToListAsync(ct);
        var actors = (await users.GetManyAsync(events.Where(x => x.ActorId is not null).Select(x => x.ActorId!.Value).Distinct().ToList(), ct)).ToDictionary(u => u.Id);
        var clauseList = await db.Clauses.AsNoTracking().Where(c => c.ExceptionId == e.Id).OrderBy(c => c.Ord).Select(c => new ExcClauseView(c.StableKey, c.ClauseNumber))
            .ToListAsync(ct);
        var renewal = await db.Exceptions.AsNoTracking().Where(x => x.RenewalOf == e.Id).OrderByDescending(x => x.CreatedAt)
            .Select(x => new { x.Code, x.Status }).FirstOrDefaultAsync(ct);
        var s = await settings.GetAsync(ct);
        var window = s.ExpiryReminderDays.DefaultIfEmpty(ExceptionPeriod.DefaultReminderDays[0]).Max();

        var myTask = route.SelectMany(x => x.Tasks).FirstOrDefault(t => t.AssigneeId == me && t.Status == "open");
        var isRequester = e.RequesterId == me;
        var readOnly = !access.CanApprove && !access.CanManage && !access.CanRevoke && !isRequester;
        var renewable = s.AllowRenewal && (isRequester || access.CanManage) && access.CanRequest
            && ExceptionStateMachine.CanRenew(e.Status, e.ExpiryDate, calendar.Today, window)
            && !(renewal is not null && renewal.Status is ExceptionStatuses.Draft or ExceptionStatuses.Pending);
        var actions = new ExcActions(
            CanDecide: myTask is not null && access.CanApprove && e.Status == ExceptionStatuses.Pending, MyTaskId: myTask?.TaskId,
            CanEdit: isRequester && e.Status == ExceptionStatuses.Draft, CanSubmit: isRequester && e.Status == ExceptionStatuses.Draft,
            CanRenew: renewable,
            CanClose: ExceptionStateMachine.CanMove(e.Status, ExceptionStatuses.Closed) && (access.CanManage || isRequester),
            CanRevoke: access.CanRevoke && e.Status == ExceptionStatuses.Approved, ReadOnly: readOnly);

        var template = e.WorkflowTemplateId is { } tid ? (await reader.TemplatesAsync(SubjectKinds.Exception, ct)).FirstOrDefault(t => t.Id == tid) : null;
        return new ExcDetail(row, e.Justification, e.ScopeText, e.ScopeSystems, clauseList, e.DocumentId, Person(people.GetValueOrDefault(e.DocumentOwnerId)),
            template?.NameEn, template?.NameAr, e.SodAdjusted, await sod.PolicyEnabledAsync(ct), e.ClosedReason, e.CloseNote, e.RevokedReason, e.DecidedAt, renewal?.Code, renewal?.Status,
            route.Select(st => new ExcRouteStep(st.NodeId, st.NameEn, st.NameAr, st.Status, st.Tasks.Select(t => new ExcRouteTask(t.TaskId, t.Code,
                Person(people.GetValueOrDefault(t.AssigneeId)), t.DelegatedFrom is { } f ? Person(people.GetValueOrDefault(f)) : null, t.Status, t.Decision, t.DueAt,
                t.DecidedAt)).ToList())).ToList(),
            events.Select(x => new ExcEventView(x.Type, x.ActorId is { } a ? Person(actors.GetValueOrDefault(a)) : null, x.At,
                JsonSerializer.Deserialize<JsonElement>(x.Data))).ToList(), actions, e.RequestedMonths, e.Imported, e.ApproverEvidence,
            await attachments.ListAsync(e, ct), isRequester && ExceptionAttachments.Editable(e.Status));
    }

    // ── Export (EXC-07) ────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<(byte[] Bytes, string FileName)> ExportAsync(ExceptionFilter f, CancellationToken ct)
    {
        if (!access.SeesAll) throw new ForbiddenException();
        var list = await Filter(Visible(), f).OrderByDescending(e => e.RiskScore).ThenBy(e => e.Code).ToListAsync(ct);
        var rows = await RowsAsync(list, ct);
        var today = calendar.Today;
        var sb = new StringBuilder();
        sb.AppendLine("code,title,document,clauses,requester,department,likelihood,impact,risk_score,risk_level,start,expiry,status,age_days");
        foreach (var r in rows)
        {
            var age = today.DayNumber - DateOnly.FromDateTime(calendar.ToTenantTime(r.CreatedAt).DateTime).DayNumber;
            sb.AppendLine(string.Join(',', Csv(r.Code), Csv(r.TitleEn ?? r.TitleAr), Csv(r.DocumentCode), Csv(string.Join(' ', r.Clauses)), Csv(r.Requester?.NameEn),
                Csv(r.Department), r.Likelihood, r.Impact, r.RiskScore, r.RiskLevel, r.StartDate.ToString("yyyy-MM-dd"), r.ExpiryDate.ToString("yyyy-MM-dd"), r.Status,
                age));
        }
        await uow.ExecuteAsync(_ =>
        {
            audit.Record("export.exceptions", "exception", "register", null, new { f.Status, f.Risk, f.Likelihood, f.Impact, f.Document, f.Department, rows = rows.Count });
            return Task.CompletedTask;
        }, ct);
        return (Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), $"exceptions-{today:yyyyMMdd}.csv");
    }

    /// <summary>CSV cell: quoted when needed; formula-leading characters are neutralised (CSV injection).</summary>
    internal static string Csv(string? v) => Epms.Kernel.Imports.CellSafety.Csv(v);

    // ── Shared ──────────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<Dictionary<Guid, List<string>>> ClausesAsync(List<Guid> ids, CancellationToken ct) =>
        (await db.Clauses.AsNoTracking().Where(c => ids.Contains(c.ExceptionId)).OrderBy(c => c.Ord).ToListAsync(ct))
            .GroupBy(c => c.ExceptionId).ToDictionary(g => g.Key, g => g.Select(c => c.ClauseNumber).ToList());

    private async Task<List<ExcRow>> RowsAsync(IReadOnlyList<ExceptionRecord> list, CancellationToken ct)
    {
        if (list.Count == 0) return [];
        var ids = list.Select(e => e.Id).ToList();
        var clauses = await ClausesAsync(ids, ct);
        var people = (await users.GetManyAsync(list.Select(e => e.RequesterId).Distinct().ToList(), ct)).ToDictionary(u => u.Id);
        var documents = (await docs.GetManyAsync(list.Select(e => e.DocumentId).Distinct().ToList(), ct)).ToDictionary(d => d.Id);
        var originals = list.Where(e => e.RenewalOf is not null).Select(e => e.RenewalOf!.Value).Distinct().ToList();
        var originalCodes = originals.Count == 0 ? new Dictionary<Guid, string>()
            : await db.Exceptions.AsNoTracking().Where(e => originals.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.Code, ct);
        var today = calendar.Today;
        return list.Select(e =>
        {
            var p = people.GetValueOrDefault(e.RequesterId);
            var d = documents.GetValueOrDefault(e.DocumentId);
            return new ExcRow(e.Id, e.Code, e.TitleEn, e.TitleAr, e.DocumentCode, d?.TitleEn, d?.TitleAr, clauses.GetValueOrDefault(e.Id) ?? [], Person(p),
                e.RequesterUnitCode, p?.OrgUnitCode == e.RequesterUnitCode ? p?.OrgUnitEn : null, p?.OrgUnitCode == e.RequesterUnitCode ? p?.OrgUnitAr : null,
                e.Likelihood, e.Impact, e.Score, e.Level, e.StartDate, e.ExpiryDate, e.ExpiryDate.DayNumber - today.DayNumber, e.Status, e.CompensatingControls,
                e.RenewalOf is { } o ? originalCodes.GetValueOrDefault(o) : null, e.CreatedAt);
        }).ToList();
    }

    internal static ExcPerson? Person(UserSummary? u) =>
        u is null ? null : new ExcPerson(u.Id, u.NameEn, u.NameAr, u.Initials, u.AvatarColor, u.JobTitleEn, u.JobTitleAr);
}
