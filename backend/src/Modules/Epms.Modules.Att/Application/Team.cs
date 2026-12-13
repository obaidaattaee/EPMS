using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Att.Domain;
using Epms.Modules.Att.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Att.Application;

public sealed record TeamMember(Guid Id, string NameEn, string? NameAr, string? JobTitleEn, string? JobTitleAr, string Initials, string AvatarColor,
    int ProgressPct, int Open, int Overdue, DateTimeOffset? LastActive);
public sealed record TeamDocument(string Code, string? TitleEn, string? TitleAr, int Pct, int Completed, int Total);
public sealed record TeamKpis(int People, int AveragePct, int FullyCompliant, int Overdue, int DueThisWeek, int OverdueTrend);
public sealed record TeamView(TeamKpis Kpis, IReadOnlyList<TeamMember> Members, int Total, IReadOnlyList<TeamDocument> ByDocument);
public sealed record TeamRemindRequest(IReadOnlyList<Guid>? UserIds, bool AllOpen = false, string? Note = null);

/// <summary>My team (ATT-11): direct and indirect reports only (SDC-05 scope Team). Another person's id answers 404.</summary>
internal sealed class TeamService(AttDbContext db, IUnitOfWork uow, ICurrentUser me, IPermissionService permissions, IClock clock, ITenantCalendar calendar,
    IUserDirectory users, IDocumentCatalogue docs, AttNotifier notify, IAuditWriter audit, AttScope scope)
{
    public const int MaxNote = 500;

    private async Task<IReadOnlySet<Guid>> ReportsAsync(CancellationToken ct)
    {
        permissions.Require(AttPermissions.ViewStatus, "team");
        return await scope.TeamAsync(ct);
    }

    public async Task<TeamView> ViewAsync(string? q, int page, int size, CancellationToken ct)
    {
        var reports = await ReportsAsync(ct);
        var people = (await users.GetManyAsync(reports.ToList(), ct)).Where(u => u.Status == "active").ToList();
        var ids = people.Select(p => p.Id).ToList();
        var rows = new List<(Guid UserId, Guid DocumentId, string Status, DateTimeOffset DueAt, DateTimeOffset? OpenedAt, DateTimeOffset? CompletedAt)>();
        foreach (var chunk in ids.Chunk(5000))
        {
            var c = chunk.ToList();
            rows.AddRange((await db.Attestations.AsNoTracking().Where(a => c.Contains(a.UserId) && (a.Status == AttStatuses.Completed || AttStatuses.Open.Contains(a.Status)))
                .Select(a => new { a.UserId, a.DocumentId, a.Status, a.DueAt, a.OpenedAt, a.CompletedAt }).ToListAsync(ct))
                .Select(a => (a.UserId, a.DocumentId, a.Status, a.DueAt, a.OpenedAt, a.CompletedAt)));
        }
        var now = clock.UtcNow;
        await calendar.GetAsync(ct);
        var weekEnd = AttDates.EndOfDay(calendar.Today.AddDays(7), calendar.TimeZone);
        var byUser = rows.GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => g.ToList());
        var members = people.Select(p =>
        {
            var mine = byUser.GetValueOrDefault(p.Id) ?? [];
            var done = mine.Count(r => r.Status == AttStatuses.Completed);
            var open = mine.Count - done;
            var overdue = mine.Count(r => r.Status != AttStatuses.Completed && r.DueAt < now);
            var last = mine.Select(r => r.CompletedAt ?? r.OpenedAt).Where(x => x is not null).Max();
            return new TeamMember(p.Id, p.NameEn, p.NameAr, p.JobTitleEn, p.JobTitleAr, p.Initials, p.AvatarColor,
                mine.Count == 0 ? 100 : AttFunnel.Pct(done, mine.Count), open, overdue, last);
        }).ToList();
        var term = q?.Trim();
        var filtered = members.Where(m => string.IsNullOrEmpty(term) || m.NameEn.Contains(term, StringComparison.OrdinalIgnoreCase)
            || (m.NameAr?.Contains(term, StringComparison.Ordinal) ?? false)).OrderByDescending(m => m.Overdue).ThenByDescending(m => m.Open)
            .ThenBy(m => m.NameEn, StringComparer.Ordinal).ToList();
        var openRows = rows.Where(r => r.Status != AttStatuses.Completed).ToList();
        var kpis = new TeamKpis(members.Count, members.Count == 0 ? 0 : (int)Math.Round(members.Average(m => m.ProgressPct)),
            members.Count(m => m.Open == 0), openRows.Count(r => r.DueAt < now), openRows.Count(r => r.DueAt >= now && r.DueAt <= weekEnd),
            openRows.Count(r => r.DueAt < now && r.DueAt >= now.AddDays(-7)));
        var docMap = (await docs.GetManyAsync(rows.Select(r => r.DocumentId).Distinct().ToList(), ct)).ToDictionary(d => d.Id);
        var byDoc = rows.GroupBy(r => r.DocumentId).Select(g =>
        {
            var d = docMap.GetValueOrDefault(g.Key);
            var done = g.Count(r => r.Status == AttStatuses.Completed);
            return new TeamDocument(d?.Code ?? "", d?.TitleEn, d?.TitleAr, AttFunnel.Pct(done, g.Count()), done, g.Count());
        }).OrderBy(x => x.Pct).ThenBy(x => x.Code, StringComparer.Ordinal).Take(12).ToList();
        size = Math.Clamp(size, 1, 100);
        return new TeamView(kpis, filtered.Skip(Math.Max(0, page - 1) * size).Take(size).ToList(), filtered.Count, byDoc);
    }

    /// <summary>A report's open and recent items; 404 outside the reporting line.</summary>
    public async Task<object> MemberAsync(Guid userId, CancellationToken ct)
    {
        var reports = await ReportsAsync(ct);
        if (!reports.Contains(userId)) throw new NotFoundException("user_not_found");
        var rows = await db.Attestations.AsNoTracking().Where(a => a.UserId == userId && a.Status != AttStatuses.Cancelled).OrderBy(a => a.DueAt).Take(200).ToListAsync(ct);
        var docMap = (await docs.GetManyAsync(rows.Select(r => r.DocumentId).Distinct().ToList(), ct)).ToDictionary(d => d.Id);
        return new
        {
            userId,
            items = rows.Select(a => new { a.Id, document = docMap.GetValueOrDefault(a.DocumentId)?.Code, a.VersionLabel, a.Status, a.DueAt, a.CompletedAt }),
        };
    }

    /// <summary>A single reminder for one open request (owner, campaign managers or the person's manager), logged as manual.</summary>
    public async Task RemindOneAsync(Attestation a, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var actor = me.Id();
        await uow.ExecuteAsync(async c =>
        {
            var row = await db.Attestations.FirstAsync(x => x.Id == a.Id, c);
            var d = await docs.GetAsync(row.DocumentId, c);
            var en = await notify.DateAsync(row.DueAt, "en", c);
            var ar = await notify.DateAsync(row.DueAt, "ar", c);
            await notify.RaiseAsync("attestation.reminder", [row.UserId], d?.Code, $"att:{row.Id:N}:manual:{now:yyyyMMddHHmmss}",
                lang => new Dictionary<string, string> { ["due_date"] = lang == "ar" ? ar : en, ["days_left"] = "" }, c);
            db.Reminders.Add(new ReminderLog { AttestationId = row.Id, Kind = ReminderKindsAtt.Manual, SentAt = now, SentBy = actor, RecipientId = row.UserId });
            row.RemindersSent++; row.LastRemindedAt = now;
            await db.SaveChangesAsync(c);
        }, ct);
    }

    /// <summary>Bulk reminder (ATT-11): one reminder per person in their language, the note on top; logged as bulk on each open item.</summary>
    public async Task<int> RemindAsync(TeamRemindRequest body, CancellationToken ct)
    {
        var reports = await ReportsAsync(ct);
        var note = body.Note?.Trim();
        if (note is { Length: > MaxNote }) throw new EpmsProblemException(422, "note_too_long");
        var requested = body.UserIds ?? [];
        if (requested.Any(u => !reports.Contains(u))) throw new NotFoundException("user_not_found");
        if (!body.AllOpen && requested.Count == 0) throw new EpmsProblemException(422, "people_required");
        var targets = body.AllOpen && requested.Count == 0 ? reports.ToList() : requested.Distinct().ToList();
        var manager = me.Id();
        var now = clock.UtcNow;
        return await uow.ExecuteAsync(async c =>
        {
            var open = new List<Attestation>();
            foreach (var chunk in targets.Chunk(5000))
            {
                var ids = chunk.ToList();
                open.AddRange(await db.Attestations.Where(a => ids.Contains(a.UserId) && AttStatuses.Open.Contains(a.Status)).ToListAsync(c));
            }
            var sent = 0;
            foreach (var person in open.GroupBy(a => a.UserId))
            {
                var first = person.OrderBy(a => a.DueAt).First();
                var d = await docs.GetAsync(first.DocumentId, c);
                var en = await notify.DateAsync(first.DueAt, "en", c);
                var ar = await notify.DateAsync(first.DueAt, "ar", c);
                var count = person.Count().ToString();
                await notify.RaiseAsync("attestation.team_reminder", [person.Key], d?.Code, $"att:team:{manager:N}:{person.Key:N}:{now:yyyyMMddHHmmss}",
                    lang => new Dictionary<string, string> { ["due_date"] = lang == "ar" ? ar : en, ["note"] = note ?? "", ["open_count"] = count }, c);
                foreach (var a in person)
                {
                    db.Reminders.Add(new ReminderLog { AttestationId = a.Id, Kind = ReminderKindsAtt.Bulk, SentAt = now, SentBy = manager, RecipientId = a.UserId });
                    a.RemindersSent++; a.LastRemindedAt = now;
                }
                sent++;
            }
            await db.SaveChangesAsync(c);
            audit.Record("att.team.reminded", "iam.user", manager.ToString(), null, new { people = sent, note = !string.IsNullOrEmpty(note) });
            return sent;
        }, ct);
    }
}
