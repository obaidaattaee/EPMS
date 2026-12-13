using System.Text.Json;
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
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Att.Application;

public sealed record CampaignCreateRequest(string? NameEn, string? NameAr, IReadOnlyList<Guid>? DocumentIds, IReadOnlyList<AudienceLine>? Audience,
    string? Kind, DateOnly? DueOn, int? RollingDays, int? MassConfirm);
public sealed record CampaignStack(int Acknowledged, int ReadFully, int Opened, int Total);
public sealed record CampaignCard(Guid Id, string NameEn, string? NameAr, string Status, string Kind, int Documents, int People, DateOnly StartsOn, DateOnly? DueOn,
    int? RollingDays, int Pct, CampaignStack Stack, int Overdue);
public sealed record CampaignKpis(int Active, int AcknowledgedActive, int AcknowledgedTrend, IReadOnlyList<int> Sparkline, int AveragePct, int OverduePeople,
    int OverdueTrend);
public sealed record CampaignList(CampaignKpis Kpis, IReadOnlyList<CampaignCard> Items, bool CanManage);
public sealed record CampaignDoc(Guid Id, string Code, string? TitleEn, string? TitleAr);
public sealed record DailyPoint(DateOnly Day, int Count, int CumulativePct);
public sealed record DeptRow(string? UnitCode, string NameEn, string NameAr, int Completed, int InProgress, int Overdue, int Pct);
public sealed record NonCompleter(Guid UserId, string NameEn, string? NameAr, string Initials, string AvatarColor, string? UnitEn, string? UnitAr, int Done,
    int Total, string Status);
public sealed record CampaignDetail(CampaignCard Campaign, IReadOnlyList<CampaignDoc> Documents, FunnelCounts Funnel, string? BiggestDrop,
    IReadOnlyList<DailyPoint> Daily, IReadOnlyList<DeptRow> ByDepartment, IReadOnlyList<NonCompleter> NonCompleters, int NonCompletersTotal, bool CanManage);

/// <summary>Campaigns (ATT-07): several documents, one audience, one due date (or rolling onboarding days), live progress from the request rows.</summary>
internal sealed class CampaignService(AttDbContext db, IUnitOfWork uow, ICurrentUser me, IPermissionService permissions, IClock clock, ITenantCalendar calendar,
    IAudienceResolver audience, IDocumentCatalogue docs, IVersionQueries versions, IPublicationReader publications, IUserDirectory users, IOrgDirectory org,
    IAuditWriter audit, AssignmentService assignments, AttNotifier notify)
{
    public const int MassThreshold = 500;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private bool CanManage => permissions.Has(AttPermissions.ManageCampaigns);

    private void RequireRead()
    {
        if (!CanManage && !permissions.HasAnyScope(AttPermissions.ViewStatus, "all")) throw new ForbiddenException();
    }

    private sealed record Row(Guid CampaignId, Guid UserId, Guid DocumentId, string Status, DateTimeOffset DueAt, DateTimeOffset? OpenedAt,
        DateTimeOffset? ReadAt, DateTimeOffset? CompletedAt);

    private async Task<List<Row>> RowsAsync(IReadOnlyCollection<Guid> campaignIds, CancellationToken ct) =>
        (await db.Attestations.AsNoTracking().Where(a => a.CampaignId != null && campaignIds.Contains(a.CampaignId.Value) && a.Status != AttStatuses.Cancelled)
            .Select(a => new { a.CampaignId, a.UserId, a.DocumentId, a.Status, a.DueAt, a.OpenedAt, a.ReadProofMetAt, a.CompletedAt }).ToListAsync(ct))
        .Select(a => new Row(a.CampaignId!.Value, a.UserId, a.DocumentId, a.Status, a.DueAt, a.OpenedAt, a.ReadProofMetAt, a.CompletedAt)).ToList();

    private static CampaignCard Card(Campaign c, int documents, IReadOnlyList<Row> rows, DateTimeOffset now)
    {
        var done = rows.Count(r => r.Status == AttStatuses.Completed);
        var read = rows.Count(r => r.Status != AttStatuses.Completed && r.ReadAt is not null);
        var opened = rows.Count(r => r.Status != AttStatuses.Completed && r.ReadAt is null && r.OpenedAt is not null);
        var people = c.Kind == CampaignKinds.Rolling ? rows.Select(r => r.UserId).Distinct().Count() : Math.Max(c.AudienceCount, rows.Select(r => r.UserId).Distinct().Count());
        var overdue = rows.Where(r => AttStatuses.IsOpen(r.Status) && r.DueAt < now).Select(r => r.UserId).Distinct().Count();
        return new CampaignCard(c.Id, c.NameEn, c.NameAr, c.Status, c.Kind, documents, people, c.StartsOn, c.DueOn, c.RollingDays,
            AttFunnel.Pct(done, rows.Count), new CampaignStack(done, read, opened, rows.Count), overdue);
    }

    public async Task<CampaignList> ListAsync(CancellationToken ct)
    {
        RequireRead();
        var campaigns = await db.Campaigns.AsNoTracking().Where(c => c.Status != CampaignStatuses.Draft).OrderByDescending(c => c.StartsOn).ToListAsync(ct);
        var counts = await db.CampaignItems.AsNoTracking().GroupBy(i => i.CampaignId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var rows = await RowsAsync(campaigns.Select(c => c.Id).ToList(), ct);
        var byCampaign = rows.GroupBy(r => r.CampaignId).ToDictionary(g => g.Key, g => (IReadOnlyList<Row>)g.ToList());
        var now = clock.UtcNow;
        var cards = campaigns.Select(c => Card(c, counts.GetValueOrDefault(c.Id), byCampaign.GetValueOrDefault(c.Id) ?? [], now)).ToList();
        var active = cards.Where(c => c.Status == CampaignStatuses.Active).ToList();
        var activeIds = active.Select(c => c.Id).ToHashSet();
        var activeRows = rows.Where(r => activeIds.Contains(r.CampaignId)).ToList();
        await calendar.GetAsync(ct);
        var tz = calendar.TimeZone;
        var today = calendar.Today;
        var spark = Enumerable.Range(0, 14).Select(i => today.AddDays(i - 13))
            .Select(day => activeRows.Count(r => r.CompletedAt is { } x && AttDates.LocalDay(x, tz) == day)).ToList();
        var kpis = new CampaignKpis(active.Count, activeRows.Count(r => r.Status == AttStatuses.Completed), spark.TakeLast(7).Sum(),
            spark, active.Count == 0 ? 0 : (int)Math.Round(active.Average(c => c.Pct)),
            activeRows.Where(r => AttStatuses.IsOpen(r.Status) && r.DueAt < now).Select(r => r.UserId).Distinct().Count(),
            activeRows.Where(r => AttStatuses.IsOpen(r.Status) && r.DueAt < now && r.DueAt >= now.AddDays(-7)).Select(r => r.UserId).Distinct().Count());
        return new CampaignList(kpis, cards, CanManage);
    }

    public async Task<CampaignDetail> DetailAsync(Guid id, int page, int size, CancellationToken ct)
    {
        RequireRead();
        var c = await db.Campaigns.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("campaign_not_found");
        var docIds = await db.CampaignItems.AsNoTracking().Where(i => i.CampaignId == id).Select(i => i.DocumentId).ToListAsync(ct);
        var docList = (await docs.GetManyAsync(docIds, ct)).OrderBy(d => d.Code, StringComparer.Ordinal).Select(d => new CampaignDoc(d.Id, d.Code, d.TitleEn, d.TitleAr)).ToList();
        var rows = await RowsAsync([id], ct);
        var now = clock.UtcNow;
        var funnel = new FunnelCounts(rows.Count, rows.Count(r => r.OpenedAt is not null), rows.Count(r => r.ReadAt is not null), rows.Count(r => r.Status == AttStatuses.Completed));
        await calendar.GetAsync(ct);
        var tz = calendar.TimeZone;
        var end = c.DueOn is { } due && due < calendar.Today ? due : calendar.Today;
        var first = c.StartsOn > end ? end : c.StartsOn;
        var completions = rows.Where(r => r.CompletedAt is not null).GroupBy(r => AttDates.LocalDay(r.CompletedAt!.Value, tz)).ToDictionary(g => g.Key, g => g.Count());
        var before = completions.Where(kv => kv.Key < first).Sum(kv => kv.Value);
        var daily = new List<DailyPoint>();
        var cumulative = before;
        for (var day = first; day <= end && daily.Count < 120; day = day.AddDays(1))
        {
            var n = completions.GetValueOrDefault(day);
            cumulative += n;
            daily.Add(new DailyPoint(day, n, AttFunnel.Pct(cumulative, rows.Count)));
        }
        if (daily.Count > 0 && before > 0) daily[0] = daily[0] with { Count = daily[0].Count + before };

        var facts = (await users.PeopleAsync(rows.Select(r => r.UserId).Distinct().ToList(), ct)).ToDictionary(p => p.Id, p => p.OrgUnitCode);
        var units = (await org.UnitsAsync(ct)).ToDictionary(u => u.Code);
        var byDept = rows.GroupBy(r => facts.GetValueOrDefault(r.UserId)).Select(g =>
        {
            var done = g.Count(r => r.Status == AttStatuses.Completed);
            var overdue = g.Count(r => AttStatuses.IsOpen(r.Status) && r.DueAt < now);
            var u = g.Key is { } code ? units.GetValueOrDefault(code) : null;
            return new DeptRow(g.Key, u?.NameEn ?? g.Key ?? "—", u?.NameAr ?? u?.NameEn ?? g.Key ?? "—", done, g.Count() - done - overdue, overdue, AttFunnel.Pct(done, g.Count()));
        }).OrderByDescending(d => d.Pct).ThenByDescending(d => d.Completed + d.InProgress + d.Overdue).Take(8).ToList();

        var pending = rows.GroupBy(r => r.UserId).Where(g => g.Any(r => AttStatuses.IsOpen(r.Status)))
            .Select(g => (UserId: g.Key, Done: g.Count(r => r.Status == AttStatuses.Completed), Total: g.Count(),
                Overdue: g.Any(r => AttStatuses.IsOpen(r.Status) && r.DueAt < now)))
            .OrderByDescending(x => x.Overdue).ThenBy(x => x.Done).ThenBy(x => x.UserId).ToList();
        size = Math.Clamp(size, 1, 50);
        var slice = pending.Skip(Math.Max(0, page - 1) * size).Take(size).ToList();
        var names = (await users.GetManyAsync(slice.Select(s => s.UserId).ToList(), ct)).ToDictionary(u => u.Id);
        var nonCompleters = slice.Select(s =>
        {
            var u = names.GetValueOrDefault(s.UserId);
            return new NonCompleter(s.UserId, u?.NameEn ?? "", u?.NameAr, u?.Initials ?? "", u?.AvatarColor ?? "", u?.OrgUnitEn, u?.OrgUnitAr, s.Done, s.Total,
                s.Overdue ? AttStatuses.Overdue : AttStatuses.InProgress);
        }).ToList();
        return new CampaignDetail(Card(c, docIds.Count, rows, now), docList, funnel, AttFunnel.BiggestDrop(funnel), daily, byDept, nonCompleters, pending.Count, CanManage);
    }

    /// <summary>
    /// Launch (ATT-07): documents in force that require acknowledgment; more than 500 people needs the typed count (BR-24). Open requests for those
    /// documents are attached to the campaign; everyone else gets a new request due on the campaign date. Rolling campaigns assign joiners only.
    /// </summary>
    public async Task<CampaignCard> CreateAsync(CampaignCreateRequest body, CancellationToken ct)
    {
        permissions.Require(AttPermissions.ManageCampaigns);
        var errors = new Dictionary<string, string[]>();
        var nameEn = body.NameEn?.Trim() ?? "";
        if (nameEn.Length is < 3 or > 160) errors["nameEn"] = ["name_required"];
        if (body.NameAr?.Trim() is { Length: > 160 }) errors["nameAr"] = ["too_long"];
        var kind = body.Kind == CampaignKinds.Rolling ? CampaignKinds.Rolling : CampaignKinds.Fixed;
        await calendar.GetAsync(ct);
        var today = calendar.Today;
        if (kind == CampaignKinds.Fixed && (body.DueOn is null || body.DueOn < today)) errors["dueOn"] = ["due_date_invalid"];
        if (kind == CampaignKinds.Rolling && body.RollingDays is not (>= 1 and <= 365)) errors["rollingDays"] = ["rolling_days_invalid"];
        var docIds = (body.DocumentIds ?? []).Distinct().ToList();
        var docList = await docs.GetManyAsync(docIds, ct);
        if (docIds.Count == 0 || docIds.Count > 20) errors["documentIds"] = ["documents_required"];
        else if (docList.Count != docIds.Count || docList.Any(d => d.Status != "published" || !d.AttestationRequired)) errors["documentIds"] = ["document_not_eligible"];
        var lines = body.Audience ?? [];
        if (lines.Count == 0) errors["audience"] = ["audience_required"];
        if (errors.Count > 0) throw new EpmsProblemException(422, "validation_failed", errors);

        // Restricted documents narrow the audience rule (BR-11): the strictest classification decides.
        var classification = docList.Any(d => d.Classification == "restricted") ? "restricted" : "internal";
        var members = (await audience.MembersAsync(lines, classification, ct)).ToList();
        if (members.Count == 0) throw new EpmsProblemException(422, "audience_required");
        if (kind == CampaignKinds.Fixed && members.Count > MassThreshold && body.MassConfirm != members.Count)
            throw new EpmsProblemException(422, "mass_confirmation_required", new Dictionary<string, string[]> { ["count"] = [members.Count.ToString()] });

        var now = clock.UtcNow;
        var campaign = new Campaign
        {
            Id = Guid.CreateVersion7(), NameEn = nameEn, NameAr = string.IsNullOrWhiteSpace(body.NameAr) ? null : body.NameAr.Trim(), Status = CampaignStatuses.Active,
            Kind = kind, Audience = JsonSerializer.Serialize(lines, Json), AudienceCount = members.Count, StartsOn = today,
            DueOn = kind == CampaignKinds.Fixed ? body.DueOn : null, RollingDays = kind == CampaignKinds.Rolling ? body.RollingDays : null,
            CreatedBy = me.Id(), CreatedAt = now,
        };
        var assigned = new HashSet<Guid>();
        await uow.ExecuteAsync(async c =>
        {
            db.Campaigns.Add(campaign);
            foreach (var d in docList) db.CampaignItems.Add(new CampaignItem { CampaignId = campaign.Id, DocumentId = d.Id });
            await db.SaveChangesAsync(c);
            if (kind == CampaignKinds.Fixed)
            {
                var due = AttDates.EndOfDay(campaign.DueOn!.Value, calendar.TimeZone);
                var memberSet = members.ToHashSet();
                foreach (var d in docList)
                {
                    var v = await versions.GetPublishedAsync(d.Id, c);
                    var p = await publications.CurrentAsync(d.Id, null, c);
                    if (v is null) continue;
                    var label = p?.VersionLabel ?? d.CurrentVersionLabel ?? "";
                    // Attach open requests (all versions of the document) of the audience.
                    foreach (var chunk in members.Chunk(5000))
                    {
                        var ids = chunk.ToList();
                        await db.Attestations.Where(a => a.DocumentId == d.Id && ids.Contains(a.UserId) && AttStatuses.Open.Contains(a.Status) && a.CampaignId == null)
                            .ExecuteUpdateAsync(s => s.SetProperty(a => a.CampaignId, campaign.Id).SetProperty(a => a.Version, a => a.Version + 1), c);
                    }
                    var covered = (await db.Attestations.AsNoTracking().Where(a => a.VersionId == v.Id
                        && (a.Status == AttStatuses.Completed || AttStatuses.Open.Contains(a.Status))).Select(a => a.UserId).ToListAsync(c)).ToHashSet();
                    var targets = memberSet.Where(u => !covered.Contains(u)).Select(u => new AssignmentService.NewRequest(u, due)).ToList();
                    foreach (var u in await assignments.InsertAsync(targets, d, v.Id, label, p?.Id, campaign.Id, AttSources.Campaign, now, c)) assigned.Add(u);
                }
                // Everyone already completed these documents or is chasing them in another campaign: an empty campaign would only mislead.
                if (!await db.Attestations.AnyAsync(a => a.CampaignId == campaign.Id, c)) throw new EpmsProblemException(422, "campaign_nothing_to_assign");
            }
            audit.Record("att.campaign.launched", "att.campaign", campaign.Id.ToString(), null,
                new { campaign.NameEn, documents = docList.Select(d => d.Code), people = members.Count, campaign.Kind, campaign.DueOn, campaign.RollingDays });
            if (assigned.Count > 0)
            {
                var en = await notify.DateAsync(AttDates.EndOfDay(campaign.DueOn!.Value, calendar.TimeZone), "en", c);
                var ar = await notify.DateAsync(AttDates.EndOfDay(campaign.DueOn!.Value, calendar.TimeZone), "ar", c);
                await notify.RaiseAsync("campaign.launched", assigned, null, $"att:campaign:{campaign.Id:N}",
                    lang => new Dictionary<string, string> { ["campaign.name"] = campaign.Name(lang), ["due_date"] = lang == "ar" ? ar : en,
                        ["document_count"] = docList.Count.ToString() }, c, "campaign", campaign.Id.ToString());
            }
        }, ct);
        return Card(campaign, docList.Count, [], now);
    }

    /// <summary>Reminds only people with open items in this campaign (one reminder each, logged as campaign).</summary>
    public async Task<int> RemindAsync(Guid id, CancellationToken ct)
    {
        permissions.Require(AttPermissions.ManageCampaigns);
        var c = await db.Campaigns.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("campaign_not_found");
        var now = clock.UtcNow;
        var actor = me.Id();
        return await uow.ExecuteAsync(async t =>
        {
            var open = await db.Attestations.Where(a => a.CampaignId == id && AttStatuses.Open.Contains(a.Status)).ToListAsync(t);
            var people = open.GroupBy(a => a.UserId).ToList();
            foreach (var group in people.GroupBy(g => g.OrderBy(a => a.DueAt).First().DocumentId))
            {
                var d = await docs.GetAsync(group.Key, t);
                var dueAt = group.Min(g => g.Min(a => a.DueAt));
                var en = await notify.DateAsync(dueAt, "en", t);
                var ar = await notify.DateAsync(dueAt, "ar", t);
                await notify.RaiseAsync("attestation.reminder", group.Select(g => g.Key).ToList(), d?.Code, $"att:campaign:{id:N}:remind:{now:yyyyMMddHHmmss}",
                    lang => new Dictionary<string, string> { ["due_date"] = lang == "ar" ? ar : en, ["days_left"] = "" }, t);
            }
            foreach (var a in open)
            {
                db.Reminders.Add(new ReminderLog { AttestationId = a.Id, Kind = ReminderKindsAtt.Campaign, SentAt = now, SentBy = actor, RecipientId = a.UserId });
                a.RemindersSent++; a.LastRemindedAt = now;
            }
            await db.SaveChangesAsync(t);
            audit.Record("att.campaign.reminded", "att.campaign", c.Id.ToString(), null, new { people = people.Count });
            return people.Count;
        }, ct);
    }

    /// <summary>
    /// Escalates the non-completers to their line managers: one notification per manager naming their people (not one per person), one
    /// reminder-log row per open request, escalation level raised in bulk.
    /// </summary>
    public async Task<int> EscalateAsync(Guid id, CancellationToken ct)
    {
        permissions.Require(AttPermissions.ManageCampaigns);
        var c = await db.Campaigns.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("campaign_not_found");
        var now = clock.UtcNow;
        var actor = me.Id();
        return await uow.ExecuteAsync(async t =>
        {
            var open = await db.Attestations.AsNoTracking().Where(a => a.CampaignId == id && AttStatuses.Open.Contains(a.Status))
                .Select(a => new { a.Id, a.UserId }).ToListAsync(t);
            var people = (await users.GetManyAsync(open.Select(a => a.UserId).Distinct().ToList(), t)).ToDictionary(u => u.Id);
            var escalated = new List<Guid>();
            var count = 0;
            foreach (var team in open.GroupBy(a => a.UserId).Where(g => people.GetValueOrDefault(g.Key)?.ManagerId is not null).GroupBy(g => people[g.Key].ManagerId!.Value))
            {
                var members = team.Select(g => people[g.Key]).OrderBy(p => p.NameEn, StringComparer.Ordinal).ToList();
                string Names(string lang) => string.Join(lang == "ar" ? "، " : ", ", members.Take(5).Select(p => p.DisplayName(lang))) + (members.Count > 5 ? $" +{members.Count - 5}" : "");
                await notify.RaiseAsync("campaign.escalation", [team.Key], null, $"att:campaign:{id:N}:esc:{team.Key:N}:{now:yyyyMMddHHmmss}",
                    lang => new Dictionary<string, string> { ["campaign.name"] = c.Name(lang), ["people_count"] = members.Count.ToString(), ["names"] = Names(lang) },
                    t, "campaign", c.Id.ToString());
                foreach (var g in team)
                    foreach (var a in g)
                    {
                        db.Reminders.Add(new ReminderLog { AttestationId = a.Id, Kind = ReminderKindsAtt.Manual, SentAt = now, SentBy = actor, RecipientId = team.Key });
                        escalated.Add(a.Id);
                    }
                count += members.Count;
            }
            await db.SaveChangesAsync(t);
            foreach (var chunk in escalated.Chunk(5000))
            {
                var ids = chunk.ToList();
                await db.Attestations.Where(a => ids.Contains(a.Id) && a.EscalationLevel < 1)
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.EscalationLevel, 1).SetProperty(a => a.Version, a => a.Version + 1), t);
            }
            audit.Record("att.campaign.escalated", "att.campaign", c.Id.ToString(), null, new { people = count });
            return count;
        }, ct);
    }

    /// <summary>Rolling campaigns: a joiner who matches gets the campaign's documents due after its onboarding days.</summary>
    public async Task OnJoinerAsync(Guid userId, CancellationToken ct)
    {
        var rolling = await db.Campaigns.AsNoTracking().Where(c => c.Status == CampaignStatuses.Active && c.Kind == CampaignKinds.Rolling).ToListAsync(ct);
        if (rolling.Count == 0) return;
        await calendar.GetAsync(ct);
        var now = clock.UtcNow;
        foreach (var c in rolling)
        {
            var lines = JsonSerializer.Deserialize<List<AudienceLine>>(c.Audience, Json) ?? [];
            if (!await audience.ContainsAsync(lines, userId, ct)) continue;
            var due = AttDates.DueAt(now, c.RollingDays ?? AssignmentService.OnboardingDays, calendar.TimeZone);
            var docIds = await db.CampaignItems.AsNoTracking().Where(i => i.CampaignId == c.Id).Select(i => i.DocumentId).ToListAsync(ct);
            foreach (var d in await docs.GetManyAsync(docIds, ct))
            {
                var v = await versions.GetPublishedAsync(d.Id, ct);
                if (v is null || d.Status != "published") continue;
                var p = await publications.CurrentAsync(d.Id, null, ct);
                var inserted = await uow.ExecuteAsync(t => assignments.InsertAsync([new AssignmentService.NewRequest(userId, due)], d, v.Id,
                    p?.VersionLabel ?? d.CurrentVersionLabel ?? "", p?.Id, c.Id, AttSources.Campaign, now, t), ct);
                if (inserted.Count == 0)
                    await uow.ExecuteAsync(t => db.Attestations.Where(a => a.UserId == userId && a.DocumentId == d.Id && AttStatuses.Open.Contains(a.Status) && a.CampaignId == null)
                        .ExecuteUpdateAsync(s => s.SetProperty(a => a.CampaignId, c.Id), t), ct);
                await assignments.AnnounceAsync(inserted, d, p?.Id, AttSources.Campaign, due, $"att:campaign:{c.Id:N}:{userId:N}", ct);
            }
        }
    }
}
