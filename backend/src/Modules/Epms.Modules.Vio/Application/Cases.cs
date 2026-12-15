using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Vio.Contracts;
using Epms.Modules.Vio.Domain;
using Epms.Modules.Vio.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Vio.Application;

public sealed record CaseFilter(string? Status, Guid? CategoryId, Guid? InvestigatorId, bool? Anonymous, string? Q);
public sealed record PersonRef(Guid Id, string Name, string Initials, string AvatarColor);
public sealed record CaseRow(Guid Id, string Ref, string Key, Guid CategoryId, string Category, string? DocumentCode, bool Anonymous, string? Severity,
    DateTimeOffset OpenedAt, string Status, PersonRef? Investigator);
public sealed record CaseKpis(int Total, int Open, int New, double? AvgDaysToClose, int? SubstantiatedPct, int ClosedLast12, IReadOnlyDictionary<string, int> ByStatus);
public sealed record MemberDto(Guid UserId, string Name, string Initials, string AvatarColor, string Role);
public sealed record MessageDto(Guid Id, string Side, string Body, DateTimeOffset At, string? Author);
public sealed record NoteDto(Guid Id, string Body, DateTimeOffset At, PersonRef Author);
public sealed record EvidenceDto(Guid Id, string Name, long Size, string Status, string Side, DateTimeOffset At);
public sealed record HistoryDto(string? From, string To, DateTimeOffset At, string? By, string? Reason);
public sealed record CaseDetail(Guid Id, string Ref, string Key, bool Anonymous, string? ReporterName, Guid CategoryId, string Category, string? DocumentCode,
    string? DocumentTitle, string Description, string Status, string? Severity, DateTimeOffset OpenedAt, DateTimeOffset? ClosedAt, string? Finding,
    PersonRef? Investigator, IReadOnlyList<MemberDto> Team, IReadOnlyList<MessageDto> Messages, IReadOnlyList<NoteDto> Notes,
    IReadOnlyList<EvidenceDto> Evidence, IReadOnlyList<HistoryDto> History, IReadOnlyList<string> NextStatuses, bool CanAssign, bool CanTransition,
    bool ItsmEnabled, string? ItsmRef, long Version);
public sealed record StatusChange(string? To, string? Reason, string? Finding);
public sealed record MemberAdd(Guid? UserId, string? Role);
public sealed record TextBody(string? Body);
public sealed record EvidenceAdd(IReadOnlyList<Guid>? FileIds);
public sealed record CasePatch(string? Severity);

/// <summary>
/// The restricted case workspace (VIO-03). Every query runs as the caller in <see cref="VioScope"/>, so the database itself only returns cases
/// the caller is on the team of (SDC-05): a permission granted by mistake still sees nothing. A case the caller can't see is a plain 404.
/// Every read writes <c>case.read</c> (AUD-01, SDC-03).
/// </summary>
internal sealed class CaseService(VioDbContext db, VioScope scope, VioAccess access, CaseCipher cipher, IUserDirectory users,
    IDocumentCatalogue documents, IFileService files, IAuditWriter audit, IOutbox outbox, IClock clock, VioNotifier notify, ReportService reports)
{
    private const string Object = "violation_case";

    public Task<IReadOnlyList<CaseRow>> ListAsync(CaseFilter f, CancellationToken ct)
    {
        access.RequireManage();
        var me = access.Me;
        var lang = access.Language;
        return scope.AsUserAsync<IReadOnlyList<CaseRow>>(me, async c =>
        {
            var q = db.Cases.AsNoTracking().AsQueryable();
            if (!string.IsNullOrWhiteSpace(f.Status))
                q = f.Status == "open" ? q.Where(x => CaseStatus.Open.Contains(x.Status)) : f.Status == "closed" ? q.Where(x => x.ClosedAt != null) : q.Where(x => x.Status == f.Status);
            if (f.CategoryId is { } cat) q = q.Where(x => x.CategoryId == cat);
            if (f.InvestigatorId is { } inv) q = q.Where(x => x.InvestigatorId == inv);
            if (f.Anonymous is { } anon) q = q.Where(x => x.Anonymous == anon);
            var rows = await q.OrderByDescending(x => x.OpenedAt).ThenByDescending(x => x.Id).Take(500).ToListAsync(c);
            var cats = await db.Categories.AsNoTracking().ToDictionaryAsync(x => x.Id, c);
            var people = await PeopleAsync(rows.Where(r => r.InvestigatorId != null).Select(r => r.InvestigatorId!.Value), lang, c);
            var list = rows.Select(r => new CaseRow(r.Id, r.Ref, r.DisplayKey, r.CategoryId, cats.GetValueOrDefault(r.CategoryId)?.Name(lang) ?? "", r.DocumentCode,
                r.Anonymous, r.Severity, r.OpenedAt, r.Status, r.InvestigatorId is { } i ? people.GetValueOrDefault(i) : null));
            if (!string.IsNullOrWhiteSpace(f.Q))
            {
                var term = f.Q.Trim();
                list = list.Where(r => r.Ref.Contains(term, StringComparison.OrdinalIgnoreCase) || r.Key.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || r.Category.Contains(term, StringComparison.OrdinalIgnoreCase) || (r.DocumentCode?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
            }
            return list.ToList();
        }, ct);
    }

    /// <summary>KPIs over the caller's visible cases only.</summary>
    public Task<CaseKpis> KpisAsync(CancellationToken ct)
    {
        access.RequireManage();
        var now = clock.UtcNow;
        return scope.AsUserAsync(access.Me, async c =>
        {
            var rows = await db.Cases.AsNoTracking().Select(x => new { x.Status, x.OpenedAt, x.ClosedAt }).ToListAsync(c);
            var closed = rows.Where(r => r.ClosedAt is { } at && at >= now.AddMonths(-12)).ToList();
            double? avg = closed.Count == 0 ? null : Math.Round(closed.Average(r => (r.ClosedAt!.Value - r.OpenedAt).TotalDays), 1);
            int? pct = closed.Count == 0 ? null : (int)Math.Round(100.0 * closed.Count(r => r.Status == CaseStatus.ClosedSub) / closed.Count);
            var byStatus = CaseStatus.All.ToDictionary(s => s, s => rows.Count(r => r.Status == s));
            return new CaseKpis(rows.Count, rows.Count(r => CaseStatus.Open.Contains(r.Status)), byStatus[CaseStatus.New], avg, pct, closed.Count, byStatus);
        }, ct);
    }

    /// <summary>Sidebar badge: new cases on the caller's team waiting for triage.</summary>
    public Task<int> NewCountAsync(CancellationToken ct) =>
        access.CanManage ? scope.AsUserAsync(access.Me, c => db.Cases.AsNoTracking().CountAsync(x => x.Status == CaseStatus.New, c), ct) : Task.FromResult(0);

    public Task<CaseDetail> GetAsync(string reference, CancellationToken ct)
    {
        access.RequireManage();
        var me = access.Me;
        var lang = access.Language;
        return scope.AsUserAsync(me, async c =>
        {
            var x = await FindAsync(reference, c);
            var cat = await db.Categories.AsNoTracking().FirstAsync(k => k.Id == x.CategoryId, c);
            var team = await db.Members.AsNoTracking().Where(m => m.CaseId == x.Id).ToListAsync(c);
            var messages = await db.Messages.Where(m => m.CaseId == x.Id).OrderBy(m => m.Id).ToListAsync(c);
            var notes = await db.Notes.AsNoTracking().Where(n => n.CaseId == x.Id).OrderBy(n => n.CreatedAt).ToListAsync(c);
            var evidence = await db.Evidence.AsNoTracking().Where(e => e.CaseId == x.Id).OrderBy(e => e.CreatedAt).ToListAsync(c);
            var history = await db.History.AsNoTracking().Where(h => h.CaseId == x.Id).OrderBy(h => h.At).ThenBy(h => h.Id).ToListAsync(c);

            var ids = team.Select(m => m.UserId).Concat(messages.Where(m => m.AuthorUserId != null).Select(m => m.AuthorUserId!.Value))
                .Concat(notes.Select(n => n.AuthorId)).Concat(history.Where(h => h.ByUser != null).Select(h => h.ByUser!.Value));
            if (x.InvestigatorId is { } inv) ids = ids.Append(inv);
            if (x.ReporterId is { } rep) ids = ids.Append(rep);
            var people = await PeopleAsync(ids, lang, c);

            var now = clock.UtcNow;
            foreach (var m in messages.Where(m => m.Direction == MessageDirection.ReporterToTeam && m.ReadAt is null)) m.ReadAt = now;

            var msgDtos = new List<MessageDto>();
            foreach (var m in messages)
                msgDtos.Add(new MessageDto(m.Id, m.Direction == MessageDirection.TeamToReporter ? "team" : "reporter", await cipher.DecryptAsync(m.Body, c), m.CreatedAt,
                    m.AuthorUserId is { } a ? people.GetValueOrDefault(a)?.Name : null));
            var noteDtos = new List<NoteDto>();
            foreach (var n in notes)
                noteDtos.Add(new NoteDto(n.Id, await cipher.DecryptAsync(n.Body, c), n.CreatedAt, people.GetValueOrDefault(n.AuthorId) ?? Unknown(n.AuthorId)));
            var evDtos = new List<EvidenceDto>();
            foreach (var e in evidence)
                evDtos.Add(await files.GetAsync(e.FileId, c) is { } f ? new EvidenceDto(e.Id, f.Name, f.Size, f.Status, e.UploadedBySide, e.CreatedAt)
                    : new EvidenceDto(e.Id, "—", 0, "missing", e.UploadedBySide, e.CreatedAt));
            var histDtos = new List<HistoryDto>();
            foreach (var h in history)
                histDtos.Add(new HistoryDto(h.FromStatus, h.ToStatus, h.At, h.ByUser is { } b ? people.GetValueOrDefault(b)?.Name : null, await cipher.DecryptOrNullAsync(h.Reason, c)));

            var doc = x.DocumentId is { } did ? await documents.GetAsync(did, c) : null;
            var isLead = access.CanAssign;
            var canTransition = isLead || x.InvestigatorId == me || x.Status == CaseStatus.New;
            var next = CaseFlow.Next(x.Status).Where(to => CaseFlow.IsReopen(x.Status, to) ? isLead : canTransition).ToList();

            audit.Record("case.read", Object, x.Id.ToString(), after: new { x.Ref });
            return new CaseDetail(x.Id, x.Ref, x.DisplayKey, x.Anonymous, x.ReporterId is { } r ? people.GetValueOrDefault(r)?.Name : null, x.CategoryId, cat.Name(lang),
                x.DocumentCode, doc is null ? null : (lang == "ar" ? doc.TitleAr ?? doc.TitleEn : doc.TitleEn ?? doc.TitleAr), await cipher.DecryptAsync(x.Description, c),
                x.Status, x.Severity, x.OpenedAt, x.ClosedAt, await cipher.DecryptOrNullAsync(x.OutcomeFinding, c),
                x.InvestigatorId is { } iv ? people.GetValueOrDefault(iv) ?? Unknown(iv) : null,
                team.OrderBy(m => m.Role == CaseRoles.Lead ? 0 : 1).ThenBy(m => m.AddedAt)
                    .Select(m => people.GetValueOrDefault(m.UserId) is { } p ? new MemberDto(m.UserId, p.Name, p.Initials, p.AvatarColor, m.Role) : new MemberDto(m.UserId, "—", "?", "slate", m.Role)).ToList(),
                msgDtos, noteDtos, evDtos, histDtos, next, isLead, canTransition, false, x.ItsmRef, x.Version);
        }, ct);
    }

    public Task ChangeStatusAsync(string reference, StatusChange body, CancellationToken ct)
    {
        access.RequireManage();
        var me = access.Me;
        return scope.AsUserAsync(me, async c =>
        {
            var x = await FindAsync(reference, c);
            var to = body.To?.Trim() ?? "";
            if (!CaseFlow.Allowed(x.Status, to)) throw new EpmsProblemException(422, "case_transition_not_allowed");
            var reopen = CaseFlow.IsReopen(x.Status, to);
            var isLead = access.CanAssign;
            if (reopen ? !isLead : !(isLead || x.InvestigatorId == me || x.Status == CaseStatus.New)) throw new EpmsProblemException(403, "case_action_not_allowed");
            var reason = body.Reason?.Trim();
            var finding = body.Finding?.Trim();
            if ((reopen || (x.Status == CaseStatus.Triage && to == CaseStatus.ClosedUnsub)) && string.IsNullOrEmpty(reason))
                throw new EpmsProblemException(400, "reason_required");
            if (x.Status == CaseStatus.Investigating && CaseStatus.IsClosed(to) && string.IsNullOrEmpty(finding))
                throw new EpmsProblemException(400, "finding_required");
            if ((reason?.Length ?? 0) > 5000 || (finding?.Length ?? 0) > 10_000)
                throw new ValidationFailedException(new Dictionary<string, string[]> { ["finding"] = ["Keep it under 10,000 characters."] });

            var now = clock.UtcNow;
            var from = x.Status;
            if (to == CaseStatus.Investigating && x.InvestigatorId is null)
            {
                // Moving on without an assigned investigator makes the person who does it the investigator.
                x.InvestigatorId = me;
                var mine = await db.Members.FirstAsync(m => m.CaseId == x.Id && m.UserId == me, c);
                mine.Role = CaseRoles.Lead;
            }
            x.Status = to;
            if (CaseStatus.IsClosed(to)) x.ClosedAt = now;
            if (reopen) x.ClosedAt = null;
            if (!string.IsNullOrEmpty(finding)) x.OutcomeFinding = await cipher.EncryptAsync(finding, c);
            x.LastActivityAt = now;
            x.Version++;
            db.History.Add(new StatusHistory
            {
                Id = Guid.CreateVersion7(), CaseId = x.Id, FromStatus = from, ToStatus = to, ByUser = me, At = now,
                Reason = string.IsNullOrEmpty(reason) ? null : await cipher.EncryptAsync(reason, c),
            });
            audit.Record(reopen ? "case.reopened" : "case.status_changed", Object, x.Id.ToString(), before: new { status = from }, after: new { status = to });
            outbox.Publish(new CaseStatusChanged(x.Id, from, to));
            if (CaseStatus.IsClosed(to)) outbox.Publish(new CaseClosed(x.Id, to, x.DocumentId));
            await notify.ReporterAsync(x, $"vio:status:{x.Id}:{history(now)}", c);
            return true;
        }, ct);

        static string history(DateTimeOffset at) => at.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public Task PatchAsync(string reference, CasePatch body, CancellationToken ct)
    {
        access.RequireManage();
        var me = access.Me;
        return scope.AsUserAsync(me, async c =>
        {
            var x = await FindAsync(reference, c);
            if (!(access.CanAssign || x.InvestigatorId == me)) throw new EpmsProblemException(403, "case_action_not_allowed");
            if (body.Severity is not null && !Severity.All.Contains(body.Severity))
                throw new ValidationFailedException(new Dictionary<string, string[]> { ["severity"] = ["Choose low, medium, high or critical."] });
            var before = x.Severity;
            x.Severity = body.Severity;
            x.Version++;
            audit.Record(AuditAction.Updated, Object, x.Id.ToString(), before: new { severity = before }, after: new { severity = x.Severity });
            return true;
        }, ct);
    }

    public Task AddMemberAsync(string reference, MemberAdd body, CancellationToken ct)
    {
        access.RequireManage();
        if (!access.CanAssign) throw new EpmsProblemException(403, "case_action_not_allowed");
        var me = access.Me;
        return scope.AsUserAsync(me, async c =>
        {
            var x = await FindAsync(reference, c);
            if (body.UserId is not { } uid) throw new ValidationFailedException(new Dictionary<string, string[]> { ["userId"] = ["Choose a person."] });
            var role = body.Role == CaseRoles.Lead ? CaseRoles.Lead : CaseRoles.Member;
            var holders = await users.ScopesByPermissionAsync(VioPermissions.ManageCases, c);
            if (!holders.ContainsKey(uid)) throw new EpmsProblemException(422, "member_not_investigator");
            var row = await db.Members.FirstOrDefaultAsync(m => m.CaseId == x.Id && m.UserId == uid, c);
            var added = row is null;
            if (row is null) db.Members.Add(row = new CaseMember { CaseId = x.Id, UserId = uid, Role = role, AddedBy = me, AddedAt = clock.UtcNow });
            if (role == CaseRoles.Lead)
            {
                foreach (var other in await db.Members.Where(m => m.CaseId == x.Id && m.UserId != uid && m.Role == CaseRoles.Lead).ToListAsync(c))
                    other.Role = CaseRoles.Member;
                row.Role = CaseRoles.Lead;
                x.InvestigatorId = uid;
                x.Version++;
            }
            audit.Record("case.member_added", Object, x.Id.ToString(), after: new { userId = uid, role });
            if (added) await notify.CaseAsync("violation.assigned", [uid], x, $"vio:member:{x.Id}:{uid}:{clock.UtcNow.ToUnixTimeSeconds()}", c);
            return true;
        }, ct);
    }

    public Task RemoveMemberAsync(string reference, Guid userId, CancellationToken ct)
    {
        access.RequireManage();
        if (!access.CanAssign) throw new EpmsProblemException(403, "case_action_not_allowed");
        return scope.AsUserAsync(access.Me, async c =>
        {
            var x = await FindAsync(reference, c);
            var row = await db.Members.FirstOrDefaultAsync(m => m.CaseId == x.Id && m.UserId == userId, c) ?? throw new NotFoundException("case_not_found");
            db.Members.Remove(row);
            if (x.InvestigatorId == userId) { x.InvestigatorId = null; x.Version++; }
            audit.Record("case.member_removed", Object, x.Id.ToString(), before: new { userId, row.Role });
            return true;
        }, ct);
    }

    public Task MessageAsync(string reference, TextBody body, CancellationToken ct)
    {
        access.RequireManage();
        var me = access.Me;
        var text = Text(body.Body, 5000);
        return scope.AsUserAsync(me, async c =>
        {
            var x = await FindAsync(reference, c);
            var now = clock.UtcNow;
            db.Messages.Add(new Message { Id = Guid.CreateVersion7(), CaseId = x.Id, Direction = MessageDirection.TeamToReporter, AuthorUserId = me, Body = await cipher.EncryptAsync(text, c), CreatedAt = now });
            x.LastActivityAt = now;
            audit.Record("case.message_sent", Object, x.Id.ToString());
            return true;
        }, ct);
    }

    public Task NoteAsync(string reference, TextBody body, CancellationToken ct)
    {
        access.RequireManage();
        var me = access.Me;
        var text = Text(body.Body, 10_000);
        return scope.AsUserAsync(me, async c =>
        {
            var x = await FindAsync(reference, c);
            db.Notes.Add(new Note { Id = Guid.CreateVersion7(), CaseId = x.Id, AuthorId = me, Body = await cipher.EncryptAsync(text, c), CreatedAt = clock.UtcNow });
            audit.Record("case.note_added", Object, x.Id.ToString());
            return true;
        }, ct);
    }

    public async Task AddEvidenceAsync(string reference, EvidenceAdd body, CancellationToken ct)
    {
        access.RequireManage();
        var ids = (body.FileIds ?? []).Distinct().ToList();
        if (ids.Count is 0 or > 10) throw new ValidationFailedException(new Dictionary<string, string[]> { ["fileIds"] = ["Attach 1 to 10 files."] });
        await reports.CheckUploadsAsync(ids, ct, VioUploads.Team);
        await scope.AsUserAsync(access.Me, async c =>
        {
            var x = await FindAsync(reference, c);
            foreach (var f in ids) db.Evidence.Add(new Evidence { Id = Guid.CreateVersion7(), CaseId = x.Id, FileId = f, UploadedBySide = "team", CreatedAt = clock.UtcNow });
            audit.Record("case.evidence_added", Object, x.Id.ToString(), after: new { count = ids.Count });
            return true;
        }, ct);
    }

    /// <summary>A short-lived download link for the case team; the download itself is audited (AUD-01).</summary>
    public Task<string> EvidenceLinkAsync(string reference, Guid evidenceId, CancellationToken ct)
    {
        access.RequireManage();
        return scope.AsUserAsync(access.Me, async c =>
        {
            var x = await FindAsync(reference, c);
            var e = await db.Evidence.AsNoTracking().FirstOrDefaultAsync(v => v.Id == evidenceId && v.CaseId == x.Id, c) ?? throw new NotFoundException("case_not_found");
            var f = await files.GetAsync(e.FileId, c);
            if (f?.DownloadUrl is not { } url) throw new EpmsProblemException(409, "evidence_not_ready");
            audit.Record("case.evidence_downloaded", Object, x.Id.ToString(), after: new { evidence = e.Id });
            return url;
        }, ct);
    }

    public Task ExportItsmAsync(string reference, CancellationToken ct)
    {
        access.RequireManage();
        // VIO-05 belongs to M20: until an ITSM integration is configured there is nothing to push to.
        throw new EpmsProblemException(422, "itsm_not_configured");
    }

    internal async Task<Case> FindAsync(string reference, CancellationToken ct)
    {
        var r = reference.Trim();
        return Guid.TryParse(r, out var id)
            ? await db.Cases.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("case_not_found")
            : await db.Cases.FirstOrDefaultAsync(x => x.Ref == r.ToUpperInvariant(), ct) ?? throw new NotFoundException("case_not_found");
    }

    private async Task<Dictionary<Guid, PersonRef>> PeopleAsync(IEnumerable<Guid> ids, string lang, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        if (list.Count == 0) return [];
        return (await users.GetManyAsync(list, ct)).ToDictionary(u => u.Id, u => new PersonRef(u.Id, u.DisplayName(lang), u.Initials, u.AvatarColor));
    }

    private static PersonRef Unknown(Guid id) => new(id, "—", "?", "slate");

    private static string Text(string? body, int max)
    {
        var t = body?.Trim() ?? "";
        if (t.Length == 0) throw new ValidationFailedException(new Dictionary<string, string[]> { ["body"] = ["Write a message."] });
        if (t.Length > max) throw new ValidationFailedException(new Dictionary<string, string[]> { ["body"] = [$"Keep it under {max:N0} characters."] });
        return t;
    }
}
