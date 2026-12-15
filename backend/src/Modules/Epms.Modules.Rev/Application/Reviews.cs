using System.Globalization;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Rev.Contracts;
using Epms.Modules.Rev.Domain;
using Epms.Modules.Rev.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Rev.Application;

public sealed record ReviewPerson(Guid Id, string NameEn, string? NameAr, string Initials, string AvatarColor);

public sealed record ReviewRow(Guid DocumentId, string Code, string TitleEn, string? TitleAr, string TypeCode, string Status, ReviewPerson? Owner,
    string DepartmentCode, string? DepartmentEn, string? DepartmentAr, int FrequencyMonths, DateOnly NextReviewDate, int DaysLeft, string Stage,
    Guid? CycleId, bool Escalated, string? PendingOutcome, Guid? RevisionVersionId, bool CanRecord, DateTimeOffset? LastRemindedAt);

public sealed record ReviewListResult(IReadOnlyList<ReviewRow> Items, int Total, string? NextCursor, DateOnly Today, bool CanRemind);

public sealed record ReviewKpis(int Due30, int Due90, int Overdue, int OverdueDelta, int? OnTimeRate, int OnTimeCount, IReadOnlyList<int> OnTimeTrend,
    IReadOnlyList<int> Offsets, int EscalateAfterDays);

public sealed record CalendarDay(DateOnly Date, int Count, int OverdueCount);

public sealed record CycleDto(Guid Id, Guid DocumentId, DateOnly DueDate, string Status, string Stage, string? Outcome, string? PendingOutcome,
    string? Notes, ReviewPerson? DecidedBy, DateTimeOffset? DecidedAt, DateTimeOffset? CompletedAt, Guid? RevisionVersionId, Guid? RetirementId,
    IReadOnlyList<ReviewPerson> EscalatedTo, DateTimeOffset OpenedAt, bool OnTime);

public sealed record ScheduleDto(int FrequencyMonths, string FrequencySource, string? OverrideReason, DateOnly AnchorDate, DateOnly NextReviewDate,
    int DaysLeft, int TypeDefaultMonths);

public sealed record DocumentReview(Guid DocumentId, string Code, string TitleEn, string? TitleAr, string Status, ReviewPerson? Owner,
    ScheduleDto? Schedule, CycleDto? OpenCycle, IReadOnlyList<CycleDto> History, bool CanRecord, bool CanConfigure, bool CanRemind);

public sealed record OutcomeRequest(string? Outcome, string? Notes, DateOnly? RetireEffectiveDate, int? MassConfirm);
public sealed record OutcomeResult(CycleDto Cycle, string DocumentCode, Guid? RevisionVersionId, Guid? RetirementId, DateTimeOffset? UndoUntil,
    DateOnly? NextReviewDate, int FrequencyMonths);
public sealed record ScheduleRequest(int? FrequencyMonths, string? Reason);
public sealed record RemindRequest(IReadOnlyList<Guid>? CycleIds);
public sealed record RemindResult(int Sent, int AlreadyReminded, int Skipped);

public sealed record ReviewListQuery(int? DueWithin, bool Overdue, Guid? Owner, string? Department, DateOnly? Date, string? Q, string? Cursor, int? Limit);

/// <summary>The Reviews screen and the document panel (REV-01..04). Scope is applied on the server (SDC-05).</summary>
internal sealed class ReviewService(RevDbContext db, IUnitOfWork uow, RevAccess access, IDocumentCatalogue docs, IDocumentTypeCatalogue types,
    IUserDirectory users, IOrgDirectory org, ITenantCalendar calendar, IClock clock, IReminderPolicy policy, IAuditWriter audit, IOutbox outbox,
    ScheduleService schedules, TypeRules typeRules, IRevisionStarter revisions, IPublishing publishing, SweepService sweep) : IReviewQuery
{
    private static readonly string[] Live = [DocumentStatuses.Published, DocumentStatuses.UnderRevision];

    private sealed record Item(ReviewSchedule Schedule, DocumentBrief Doc, ReviewCycle? Cycle);

    /// <summary>Every live document the caller may see with its schedule and open cycle. Owners are filtered in the database; only the
    /// list columns are read (M13 load: 5,000 documents per tenant).</summary>
    private async Task<(List<Item> Items, DateOnly Today)> VisibleAsync(CancellationToken ct)
    {
        await calendar.GetAsync(ct);
        var today = calendar.Today;
        var documents = (await docs.ListBriefsAsync(Live, access.SeesAll ? null : access.Me, ct)).ToDictionary(d => d.Id);
        var all = access.SeesAll
            ? await db.Schedules.AsNoTracking().ToListAsync(ct)
            : await db.Schedules.AsNoTracking().Where(s => documents.Keys.Contains(s.DocumentId)).ToListAsync(ct);
        var open = (await db.Cycles.AsNoTracking().Where(c => c.Status == CycleStatuses.Open).ToListAsync(ct))
            .Where(c => documents.ContainsKey(c.DocumentId)).ToDictionary(c => c.DocumentId);
        var items = all.Where(s => documents.ContainsKey(s.DocumentId)).Select(s => new Item(s, documents[s.DocumentId], open.GetValueOrDefault(s.DocumentId))).ToList();
        return (items, today);
    }

    private static DateOnly DueOf(Item i) => i.Cycle?.DueDate ?? i.Schedule.NextReviewDate;

    public async Task<ReviewListResult> ListAsync(ReviewListQuery q, CancellationToken ct)
    {
        var (items, today) = await VisibleAsync(ct);
        var window = q.DueWithin is > 0 and var w ? w : ReviewDefaults.ListWindowDays;
        IEnumerable<Item> rows = items;
        if (q.Date is { } date) rows = rows.Where(i => DueOf(i) == date);
        else if (q.Overdue) rows = rows.Where(i => DueOf(i) < today);
        else rows = rows.Where(i => DueOf(i) <= today.AddDays(window));
        if (q.Owner is { } owner && access.SeesAll) rows = rows.Where(i => i.Doc.OwnerId == owner);
        if (!string.IsNullOrWhiteSpace(q.Department)) rows = rows.Where(i => string.Equals(i.Doc.DepartmentCode, q.Department, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(q.Q))
        {
            var term = q.Q.Trim();
            rows = rows.Where(i => i.Doc.Code.Contains(term, StringComparison.OrdinalIgnoreCase) || (i.Doc.TitleEn ?? "").Contains(term, StringComparison.OrdinalIgnoreCase)
                || (i.Doc.TitleAr ?? "").Contains(term, StringComparison.Ordinal));
        }
        var ordered = rows.OrderBy(i => DueOf(i) < today ? 0 : 1).ThenBy(DueOf).ThenBy(i => i.Doc.Code, StringComparer.Ordinal).ToList();
        var offset = int.TryParse(q.Cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var o) ? o : 0;
        var limit = Math.Clamp(q.Limit ?? ReviewDefaults.RemindMaxCycles, 1, ReviewDefaults.RemindMaxCycles * 5);
        var page = ordered.Skip(offset).Take(limit).ToList();
        var people = await PeopleAsync(page.Select(i => i.Doc.OwnerId), ct);
        var units = (await org.UnitsAsync(ct)).ToDictionary(u => u.Code, StringComparer.OrdinalIgnoreCase);
        var cycleIds = page.Where(i => i.Cycle is not null).Select(i => i.Cycle!.Id).ToList();
        var lastManual = (await db.Reminders.AsNoTracking().Where(r => cycleIds.Contains(r.CycleId)).GroupBy(r => r.CycleId)
            .Select(g => new { g.Key, At = g.Max(r => r.SentAt) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.At);
        var result = page.Select(i =>
        {
            units.TryGetValue(i.Doc.DepartmentCode, out var unit);
            var due = DueOf(i);
            return new ReviewRow(i.Doc.Id, i.Doc.Code, i.Doc.Title("en"), i.Doc.TitleAr, i.Doc.TypeCode, i.Doc.Status, people.GetValueOrDefault(i.Doc.OwnerId),
                i.Doc.DepartmentCode, unit?.NameEn, unit?.NameAr, i.Schedule.FrequencyMonths, due, due.DayNumber - today.DayNumber,
                i.Cycle?.Stage ?? ReviewStages.None, i.Cycle?.Id, i.Cycle?.Stage == ReviewStages.Escalated, i.Cycle?.PendingOutcome, i.Cycle?.RevisionVersionId,
                access.CanRecordFor(i.Doc.OwnerId) && i.Cycle is not null, i.Cycle is { } c ? lastManual.GetValueOrDefault(c.Id) is var at && at != default ? at : null : null);
        }).ToList();
        var next = offset + page.Count < ordered.Count ? (offset + page.Count).ToString(CultureInfo.InvariantCulture) : null;
        return new ReviewListResult(result, ordered.Count, next, today, access.CanRemind);
    }

    public async Task<ReviewKpis> KpisAsync(CancellationToken ct)
    {
        var (items, today) = await VisibleAsync(ct);
        var days = items.Select(i => DueOf(i).DayNumber - today.DayNumber).ToList();
        var overdue = days.Count(d => d < 0);
        var overdueDelta = days.Count(d => d is < 0 and >= -7);
        var visible = items.Select(i => i.Doc.Id).ToHashSet();
        var since = today.AddMonths(-ReviewDefaults.OnTimeMonths);
        var sinceUtc = Start(since);
        var done = (await db.Cycles.AsNoTracking().Where(c => c.Status == CycleStatuses.Completed && c.DecidedAt >= sinceUtc).ToListAsync(ct))
            .Where(c => access.SeesAll || visible.Contains(c.DocumentId)).Select(c => (Day: Local(c.DecidedAt!.Value), OnTime: ReviewRules.OnTime(c.DueDate, Local(c.DecidedAt!.Value))))
            .OrderBy(x => x.Day).ToList();
        int? rate = done.Count == 0 ? null : (int)Math.Round(100.0 * done.Count(x => x.OnTime) / done.Count);
        // Running rate over the window, one point per month (the last point equals the headline).
        var trend = new List<int>();
        for (var k = ReviewDefaults.OnTimeMonths - 2; k >= 0; k--)
        {
            var end = new DateOnly(today.Year, today.Month, 1).AddMonths(-k + 1);
            var upTo = done.Where(x => x.Day < end).ToList();
            if (upTo.Count > 0) trend.Add((int)Math.Round(100.0 * upTo.Count(x => x.OnTime) / upTo.Count));
        }
        var rule = await policy.GetAsync(ReminderKinds.Review, ct);
        var offsets = rule.Steps.Where(s => s.Action != "escalate" && s.OffsetDays < 0).Select(s => -s.OffsetDays).OrderDescending().ToList();
        var escalate = rule.Steps.Where(s => s.Action == "escalate").Select(s => s.OffsetDays).DefaultIfEmpty(0).Min();
        return new ReviewKpis(days.Count(d => d >= 0 && d <= ReviewDefaults.KpiSoonDays), days.Count(d => d >= 0 && d <= ReviewDefaults.KpiLaterDays),
            overdue, overdueDelta, rate, done.Count, trend, offsets, escalate);
    }

    public async Task<IReadOnlyList<CalendarDay>> CalendarAsync(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var (items, today) = await VisibleAsync(ct);
        var start = from ?? today.AddMonths(-1);
        var end = to ?? today.AddMonths(ReviewDefaults.OnTimeMonths);
        return items.Select(DueOf).Where(d => d >= start && d <= end).GroupBy(d => d).OrderBy(g => g.Key)
            .Select(g => new CalendarDay(g.Key, g.Count(), g.Key < today ? g.Count() : 0)).ToList();
    }

    public async Task<DocumentReview> DocumentAsync(Guid documentId, CancellationToken ct)
    {
        var d = await docs.GetAsync(documentId, ct);
        if (d is null || !access.CanSee(d)) throw new NotFoundException("document_not_found");
        await calendar.GetAsync(ct);
        var today = calendar.Today;
        var s = await db.Schedules.AsNoTracking().FirstOrDefaultAsync(x => x.DocumentId == documentId, ct);
        var cycles = await db.Cycles.AsNoTracking().Where(c => c.DocumentId == documentId).OrderByDescending(c => c.DueDate).ThenByDescending(c => c.OpenedAt).ToListAsync(ct);
        var people = await PeopleAsync(cycles.SelectMany(c => c.EscalatedTo.Concat(c.DecidedBy is { } x ? [x] : [])).Append(d.OwnerId), ct);
        var type = await types.GetAsync(d.TypeCode, ct);
        var (_, _, ownerOverride) = await typeRules.GetAsync(d.TypeCode, ct);
        var open = cycles.FirstOrDefault(c => c.Status == CycleStatuses.Open);
        var schedule = s is null ? null : new ScheduleDto(s.FrequencyMonths, s.FrequencySource, s.OverrideReason, s.AnchorDate, open?.DueDate ?? s.NextReviewDate,
            (open?.DueDate ?? s.NextReviewDate).DayNumber - today.DayNumber, type?.ReviewMonths ?? s.FrequencyMonths);
        return new DocumentReview(d.Id, d.Code, d.Title("en"), d.TitleAr, d.Status, people.GetValueOrDefault(d.OwnerId), schedule,
            open is null ? null : Dto(open, people), [.. cycles.Where(c => c.Status != CycleStatuses.Open).Select(c => Dto(c, people))],
            access.CanRecord(d) && open is not null && Live.Contains(d.Status), access.CanConfigureAll || (access.CanConfigureOwn(d) && ownerOverride),
            access.CanRemind);
    }

    /// <summary>REV-01 override. Owners need review.configure (own docs) and a type rule that allows it (else review_override_not_allowed).</summary>
    public async Task<ScheduleDto> SetScheduleAsync(Guid documentId, ScheduleRequest r, CancellationToken ct)
    {
        var d = await docs.GetAsync(documentId, ct);
        if (d is null || !access.CanSee(d)) throw new NotFoundException("document_not_found");
        if (!access.CanConfigureAll)
        {
            if (!access.CanConfigureOwn(d)) throw new EpmsProblemException(403, "forbidden");
            if (!(await typeRules.GetAsync(d.TypeCode, ct)).OwnerOverride) throw new EpmsProblemException(403, "review_override_not_allowed");
        }
        var errors = new Dictionary<string, string[]>();
        if (r.FrequencyMonths is not (>= 1 and <= ReviewDefaults.MaxFrequencyMonths)) errors["frequencyMonths"] = ["review_frequency_invalid"];
        if (string.IsNullOrWhiteSpace(r.Reason)) errors["reason"] = ["review_reason_required"];
        else if (r.Reason.Length > ReviewDefaults.NotesMax) errors["reason"] = ["review_notes_too_long"];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        await calendar.GetAsync(ct);
        var type = await types.GetAsync(d.TypeCode, ct);
        return await uow.ExecuteAsync(async c =>
        {
            var s = await db.Schedules.FirstOrDefaultAsync(x => x.DocumentId == documentId, c) ?? throw new EpmsProblemException(409, "review_not_scheduled");
            var before = new { frequency = s.FrequencyMonths, source = s.FrequencySource, next = s.NextReviewDate };
            var months = r.FrequencyMonths!.Value;
            var source = type is not null && months == type.ReviewMonths ? FrequencySources.TypeDefault : FrequencySources.Override;
            await schedules.SetFrequencyAsync(s, months, source, r.Reason!.Trim(), c);
            // The open cycle was for the old date: close it so the sweep opens one for the new date (an outcome in progress keeps it).
            if (await db.Cycles.FirstOrDefaultAsync(x => x.DocumentId == documentId && x.Status == CycleStatuses.Open, c) is { PendingOutcome: null } open
                && open.DueDate != s.NextReviewDate)
            {
                open.Status = CycleStatuses.Cancelled; open.CompletedAt = null; open.Version++;
            }
            await db.SaveChangesAsync(c);
            audit.Record("review.schedule_changed", "lib.document", d.Code, before, new { frequency = s.FrequencyMonths, source = s.FrequencySource, next = s.NextReviewDate, reason = s.OverrideReason });
            return new ScheduleDto(s.FrequencyMonths, s.FrequencySource, s.OverrideReason, s.AnchorDate, s.NextReviewDate,
                s.NextReviewDate.DayNumber - calendar.Today.DayNumber, type?.ReviewMonths ?? s.FrequencyMonths);
        }, ct);
    }

    /// <summary>REV-03. No change closes the cycle now; Minor/Major open the draft and Retire starts M09's retirement (the cycle closes on their events).</summary>
    public async Task<OutcomeResult> RecordOutcomeAsync(Guid cycleId, OutcomeRequest r, CancellationToken ct)
    {
        var cycle = await db.Cycles.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cycleId, ct) ?? throw new NotFoundException("review_cycle_not_found");
        var d = await docs.GetAsync(cycle.DocumentId, ct) ?? throw new NotFoundException("review_cycle_not_found");
        if (!access.CanRecord(d)) throw new EpmsProblemException(403, "forbidden");
        if (cycle.Status == CycleStatuses.Completed) throw new EpmsProblemException(409, "cycle_already_completed");
        if (cycle.Status != CycleStatuses.Open) throw new EpmsProblemException(409, "cycle_not_open");
        if (cycle.PendingOutcome is not null) throw new EpmsProblemException(409, "review_outcome_pending");
        var errors = ReviewRules.Validate(new OutcomeInput(r.Outcome, r.Notes), ReviewDefaults.NotesMax);
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        await calendar.GetAsync(ct);
        var today = calendar.Today;
        var notes = string.IsNullOrWhiteSpace(r.Notes) ? null : r.Notes.Trim();
        var me = access.Me;
        var now = clock.UtcNow;
        Guid? revision = null;
        RetireResult? retire = null;
        if (r.Outcome is Outcomes.Minor or Outcomes.Major) revision = await revisions.StartRevisionAsync(d.Id, r.Outcome, ct);
        if (r.Outcome == Outcomes.Retire) retire = await publishing.RetireForReviewAsync(d.Id, notes!, r.RetireEffectiveDate ?? today, r.MassConfirm, ct);
        return await uow.ExecuteAsync(async c =>
        {
            var row = await db.Cycles.FirstOrDefaultAsync(x => x.Id == cycleId, c) ?? throw new NotFoundException("review_cycle_not_found");
            if (row.Status != CycleStatuses.Open || row.PendingOutcome is not null) throw new EpmsProblemException(409, "cycle_already_completed");
            row.Notes = notes; row.DecidedBy = me; row.DecidedAt = now; row.Version++;
            DateOnly? nextDate = null;
            var months = 0;
            if (r.Outcome == Outcomes.NoChange)
            {
                row.Status = CycleStatuses.Completed; row.Outcome = Outcomes.NoChange; row.CompletedAt = now;
                await db.SaveChangesAsync(c);
                var s = await schedules.AnchorAsync(d.Id, today, c);
                nextDate = s?.NextReviewDate; months = s?.FrequencyMonths ?? 0;
                outbox.Publish(new ReviewCompleted(d.Id, row.Id, Outcomes.NoChange, nextDate) { ActorId = me });
            }
            else
            {
                row.PendingOutcome = r.Outcome;
                row.RevisionVersionId = revision;
                if (retire is not null) { row.RetirementId = retire.RetirementId; row.StageBeforeRetire = row.Stage; }
                await db.SaveChangesAsync(c);
            }
            audit.Record("review.outcome_recorded", "lib.document", d.Code, new { cycle = row.Id, stage = row.Stage },
                new { cycle = row.Id, outcome = r.Outcome, notes, revision, retirement = retire?.RetirementId, next = nextDate });
            var people = await PeopleAsync([me, .. row.EscalatedTo], c);
            return new OutcomeResult(Dto(row, people), d.Code, revision, retire?.RetirementId, retire?.UndoUntil, nextDate, months);
        }, ct);
    }

    /// <summary>Undo of a Retire outcome within M09's window: the cycle goes back to waiting for an outcome at its stage.</summary>
    public async Task<CycleDto> UndoRetireAsync(Guid cycleId, CancellationToken ct)
    {
        var cycle = await db.Cycles.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cycleId, ct) ?? throw new NotFoundException("review_cycle_not_found");
        var d = await docs.GetAsync(cycle.DocumentId, ct) ?? throw new NotFoundException("review_cycle_not_found");
        if (!access.CanRecord(d)) throw new EpmsProblemException(403, "forbidden");
        if (cycle.PendingOutcome != Outcomes.Retire || cycle.RetirementId is not { } retirement) throw new EpmsProblemException(409, "undo_window_closed");
        await publishing.UndoRetireForReviewAsync(retirement, ct);
        return await uow.ExecuteAsync(async c =>
        {
            var row = await db.Cycles.FirstAsync(x => x.Id == cycleId, c);
            Reopen(row);
            await db.SaveChangesAsync(c);
            audit.Record("review.retire_undone", "lib.document", d.Code, new { cycle = row.Id }, new { stage = row.Stage });
            return Dto(row, await PeopleAsync(row.EscalatedTo, c));
        }, ct);
    }

    internal static void Reopen(ReviewCycle row)
    {
        row.PendingOutcome = null; row.RetirementId = null; row.Notes = null; row.DecidedBy = null; row.DecidedAt = null;
        if (row.StageBeforeRetire is { } stage) { row.Stage = stage; row.StageRank = ReviewStages.Rank(stage); }
        row.StageBeforeRetire = null; row.Version++;
    }

    /// <summary>REV-04 bulk "Remind owners": one reminder per owner per call and at most one per owner per 24 h.</summary>
    public async Task<RemindResult> RemindAsync(RemindRequest r, CancellationToken ct)
    {
        if (!access.CanRemind) throw new EpmsProblemException(403, "forbidden");
        var ids = (r.CycleIds ?? []).Distinct().ToList();
        if (ids.Count == 0) throw new ValidationFailedException(new Dictionary<string, string[]> { ["cycleIds"] = ["review_remind_empty"] });
        if (ids.Count > ReviewDefaults.RemindMaxCycles) throw new ValidationFailedException(new Dictionary<string, string[]> { ["cycleIds"] = ["review_remind_too_many"] });
        await calendar.GetAsync(ct);
        var today = calendar.Today;
        var now = clock.UtcNow;
        var cooldown = now - ReviewDefaults.RemindCooldown;
        var cycles = await db.Cycles.AsNoTracking().Where(c => ids.Contains(c.Id) && c.Status == CycleStatuses.Open).ToListAsync(ct);
        var documents = (await docs.GetManyAsync([.. cycles.Select(c => c.DocumentId)], ct)).Where(d => Live.Contains(d.Status)).ToDictionary(d => d.Id);
        var owners = documents.Values.Select(d => d.OwnerId).Distinct().ToList();
        var recent = (await db.Reminders.AsNoTracking().Where(x => x.Kind == ReminderKindsLog.Manual && owners.Contains(x.RecipientId) && x.SentAt > cooldown)
            .Select(x => x.RecipientId).Distinct().ToListAsync(ct)).ToHashSet();
        int sent = 0, already = 0, skipped = ids.Count - cycles.Count;
        var reminded = new HashSet<Guid>();
        foreach (var cycle in cycles)
        {
            if (!documents.TryGetValue(cycle.DocumentId, out var d)) { skipped++; continue; }
            if (recent.Contains(d.OwnerId) || reminded.Contains(d.OwnerId)) { already++; continue; }
            reminded.Add(d.OwnerId);
            await uow.ExecuteAsync(async c =>
            {
                db.Reminders.Add(new ReminderLog { IdempotencyKey = $"{cycle.Id:N}:manual:{d.OwnerId:N}:{now.UtcTicks}", CycleId = cycle.Id, Stage = cycle.Stage,
                    RecipientId = d.OwnerId, Kind = ReminderKindsLog.Manual, OnDay = today, SentAt = now });
                await sweep.RemindAsync(d, cycle, cycle.Stage, today, $"rev:{cycle.Id}:manual:{now.UtcTicks}", c);
                await db.SaveChangesAsync(c);
                audit.Record("review.reminded", "lib.document", d.Code, after: new { cycle = cycle.Id, owner = d.OwnerId });
            }, ct);
            sent++;
        }
        return new RemindResult(sent, already, skipped);
    }

    // ── IReviewQuery ────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<ReviewScheduleInfo?> GetScheduleAsync(Guid documentId, CancellationToken ct) =>
        (await GetSchedulesAsync([documentId], ct)).GetValueOrDefault(documentId);

    public async Task<IReadOnlyDictionary<Guid, ReviewScheduleInfo>> GetSchedulesAsync(IReadOnlyCollection<Guid> documentIds, CancellationToken ct)
    {
        await calendar.GetAsync(ct);
        var today = calendar.Today;
        var ids = documentIds.ToList();
        var rows = await db.Schedules.AsNoTracking().Where(s => ids.Contains(s.DocumentId)).ToListAsync(ct);
        var open = await db.Cycles.AsNoTracking().Where(c => c.Status == CycleStatuses.Open && ids.Contains(c.DocumentId)).ToDictionaryAsync(c => c.DocumentId, ct);
        return rows.ToDictionary(s => s.DocumentId, s => Info(s, open.GetValueOrDefault(s.DocumentId), today));
    }

    public async Task<IReadOnlyList<ReviewScheduleInfo>> ListDueAsync(ReviewDueFilter filter, CancellationToken ct)
    {
        var (items, today) = await VisibleAsync(ct);
        var window = filter.DueWithinDays ?? ReviewDefaults.ListWindowDays;
        return items.Where(i => filter.Date is { } date ? DueOf(i) == date : filter.OverdueOnly ? DueOf(i) < today : DueOf(i) <= today.AddDays(window))
            .Where(i => filter.Department is null || string.Equals(i.Doc.DepartmentCode, filter.Department, StringComparison.OrdinalIgnoreCase))
            .OrderBy(DueOf).Select(i => Info(i.Schedule, i.Cycle, today)).ToList();
    }

    private static ReviewScheduleInfo Info(ReviewSchedule s, ReviewCycle? open, DateOnly today)
    {
        var due = open?.DueDate ?? s.NextReviewDate;
        var days = ReviewRules.DaysOverdue(due, today);
        return new ReviewScheduleInfo(s.DocumentId, s.FrequencyMonths, s.FrequencySource, s.AnchorDate, due, open?.Stage ?? ReviewStages.None, days > 0, days, open?.Id);
    }

    // ── helpers ────────────────────────────────────────────────────────────────────────────────────────────────

    private DateOnly Local(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, calendar.TimeZone).DateTime);

    private DateTimeOffset Start(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, calendar.TimeZone.GetUtcOffset(local)).ToUniversalTime();
    }

    private CycleDto Dto(ReviewCycle c, IReadOnlyDictionary<Guid, ReviewPerson> people) =>
        new(c.Id, c.DocumentId, c.DueDate, c.Status, c.Stage, c.Outcome, c.PendingOutcome, c.Notes, c.DecidedBy is { } by ? people.GetValueOrDefault(by) : null,
            c.DecidedAt, c.CompletedAt, c.RevisionVersionId, c.RetirementId, [.. c.EscalatedTo.Select(people.GetValueOrDefault).OfType<ReviewPerson>()], c.OpenedAt,
            c.DecidedAt is { } at && ReviewRules.OnTime(c.DueDate, Local(at)));

    private async Task<IReadOnlyDictionary<Guid, ReviewPerson>> PeopleAsync(IEnumerable<Guid> ids, CancellationToken ct) =>
        (await users.GetManyAsync([.. ids.Distinct()], ct)).ToDictionary(u => u.Id, u => new ReviewPerson(u.Id, u.NameEn, u.NameAr, u.Initials, u.AvatarColor));
}
