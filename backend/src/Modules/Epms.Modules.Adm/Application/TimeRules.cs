using System.Collections.Concurrent;
using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Adm.Domain;
using Epms.Modules.Adm.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Adm.Application;

public sealed record HolidayDto(Guid Id, string NameEn, string NameAr, DateOnly From, DateOnly To, bool RecurringHijri, int Year, bool Projected);
public sealed record CalendarDto(string TimeZone, IReadOnlyList<int> WorkingDays, string Display, IReadOnlyList<HolidayDto> Holidays, int Year, long Version);
public sealed record SaveCalendarRequest(string TimeZone, IReadOnlyList<int> WorkingDays, string Display);
public sealed record CreateHolidayRequest(string NameEn, string NameAr, DateOnly From, DateOnly To, bool RecurringHijri);
public sealed record ComputeDto(DateOnly Date, bool WorkingDay, string TextEn, string TextAr);
public sealed record ReminderPolicyDto(string Kind, IReadOnlyList<ReminderStep> Steps, int? RepeatEveryDays, int? DefaultDueDays, bool CountWorkingDays,
    int? MaxMonths, long Version);
public sealed record SaveReminderPolicyRequest(IReadOnlyList<ReminderStep> Steps, int? RepeatEveryDays, int? DefaultDueDays, bool CountWorkingDays, int? MaxMonths);
public sealed record PreviewReminderRequest(IReadOnlyList<ReminderStep> Steps, int? RepeatEveryDays, bool CountWorkingDays, DateOnly Due);
public sealed record ScheduledStepDto(DateOnly Date, ReminderStep Step, bool Repeat);

internal sealed record CalendarSnapshot(string TimeZone, IReadOnlyList<int> WorkingDays, string Display, IReadOnlyList<HolidaySnapshot> Holidays);
internal sealed record HolidaySnapshot(string NameEn, string NameAr, DateOnly From, DateOnly To, bool RecurringHijri);
internal sealed record PolicySnapshot(IReadOnlyList<ReminderStep> Steps, int? RepeatEveryDays, int? DefaultDueDays, bool CountWorkingDays, int? MaxMonths);

/// <summary>Per-tenant calendar rules cached in memory for synchronous scheduler calls; writes on this instance invalidate at once, others within 30 s.</summary>
public sealed class CalendarCache
{
    internal static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<Guid, (CalendarInfo Info, WorkingCalendar Rules, DateTimeOffset At)> _items = new();

    internal bool TryGet(Guid tenant, DateTimeOffset now, out (CalendarInfo Info, WorkingCalendar Rules) entry)
    {
        if (_items.TryGetValue(tenant, out var e) && now - e.At < Ttl) { entry = (e.Info, e.Rules); return true; }
        entry = default;
        return false;
    }

    internal void Set(Guid tenant, CalendarInfo info, WorkingCalendar rules, DateTimeOffset now) => _items[tenant] = (info, rules, now);
    public void Invalidate(Guid tenant) => _items.TryRemove(tenant, out _);
}

/// <summary>ITenantCalendar: the tenant's time zone, working days, holidays and Hijri display (replaces the kernel stub).</summary>
public sealed class AdmTenantCalendar(AdmDbContext db, ITenantContext tenant, IClock clock, CalendarCache cache) : ITenantCalendar
{
    private (CalendarInfo Info, WorkingCalendar Rules) Load()
    {
        if (cache.TryGet(tenant.TenantId, clock.UtcNow, out var e)) return e;
        var cal = db.Calendars.AsNoTracking().FirstOrDefault() ?? new CalendarSettings();
        var holidays = db.Holidays.AsNoTracking().ToList();
        return Store(cal, holidays);
    }

    private async Task<(CalendarInfo Info, WorkingCalendar Rules)> LoadAsync(CancellationToken ct)
    {
        if (cache.TryGet(tenant.TenantId, clock.UtcNow, out var e)) return e;
        var cal = await db.Calendars.AsNoTracking().FirstOrDefaultAsync(ct) ?? new CalendarSettings();
        var holidays = await db.Holidays.AsNoTracking().ToListAsync(ct);
        return Store(cal, holidays);
    }

    private (CalendarInfo, WorkingCalendar) Store(CalendarSettings cal, List<Holiday> holidays)
    {
        var info = new CalendarInfo(cal.TimeZone, WorkingCalendar.DaysOf(cal.WorkingDays), cal.Display,
            holidays.OrderBy(h => h.DateFrom).Select(h => new HolidayInfo(h.Id, h.NameEn, h.NameAr, h.DateFrom, h.DateTo, h.RecurringHijri, h.Year)).ToList(), cal.Version);
        var rules = new WorkingCalendar(cal.WorkingDays, holidays.Select(h => new HolidayRule(h.DateFrom, h.DateTo, h.RecurringHijri)).ToList());
        cache.Set(tenant.TenantId, info, rules, clock.UtcNow);
        return (info, rules);
    }

    public TimeZoneInfo TimeZone => TimeZoneInfo.TryFindSystemTimeZoneById(Load().Info.TimeZone, out var tz) ? tz : TimeZoneInfo.Utc;
    public DateTimeOffset ToTenantTime(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, TimeZone);
    public DateOnly Today => DateOnly.FromDateTime(ToTenantTime(clock.UtcNow).DateTime);
    public bool IsWorkingDay(DateOnly day) => Load().Rules.IsWorkingDay(day);
    public DateOnly AddWorkingDays(DateOnly start, int days) => Load().Rules.AddWorkingDays(start, days);

    public async Task<CalendarInfo> GetAsync(CancellationToken ct) => (await LoadAsync(ct)).Info;
    public async Task<bool> IsWorkingDayAsync(DateOnly day, CancellationToken ct) => (await LoadAsync(ct)).Rules.IsWorkingDay(day);
    public async Task<DateOnly> AddDaysAsync(DateOnly start, int days, bool workingDaysOnly, CancellationToken ct) =>
        (await LoadAsync(ct)).Rules.AddDays(start, days, workingDaysOnly);
    public string Format(DateOnly day, string language, string? display = null) => DateDisplay.Format(day, language, display ?? Load().Info.Display);
}

/// <summary>IReminderPolicy: tenant rule sets and the dated schedule for one item.</summary>
public sealed class ReminderPolicyService(AdmDbContext db, ITenantCalendar calendar) : IReminderPolicy
{
    public async Task<ReminderPolicyInfo> GetAsync(string kind, CancellationToken ct)
    {
        var row = await db.ReminderPolicies.AsNoTracking().FirstOrDefaultAsync(p => p.Kind == kind, ct)
            ?? throw new NotFoundException("unknown_reminder_policy");
        return new ReminderPolicyInfo(row.Kind, TimeRuleHandlers.Steps(row), row.RepeatEveryDays, row.DefaultDueDays, row.CountWorkingDays, row.MaxMonths, row.Version);
    }

    public async Task<IReadOnlyList<ScheduledReminder>> ScheduleAsync(string kind, DateOnly due, CancellationToken ct)
    {
        var p = await GetAsync(kind, ct);
        var info = await calendar.GetAsync(ct);
        _ = info; // loads the cache once for the synchronous AddWorkingDays calls below
        return TimeRuleHandlers.Schedule(p.Steps, p.RepeatEveryDays, p.CountWorkingDays, due, calendar).Select(s => new ScheduledReminder(s.Date, s.Step)).ToList();
    }

    public async Task<DateOnly> DueDateAsync(string kind, DateOnly assigned, CancellationToken ct)
    {
        var p = await GetAsync(kind, ct);
        if (p.DefaultDueDays is not { } days) throw new EpmsProblemException(409, "no_default_due");
        return await calendar.AddDaysAsync(assigned, days, p.CountWorkingDays, ct);
    }
}

/// <summary>Working calendar, public holidays and reminder rule sets (ADM-07, ADM-11). Writes need config.documents.</summary>
public sealed class TimeRuleHandlers(
    AdmDbContext db, IUnitOfWork uow, IAuditWriter audit, IOutbox outbox, IPermissionService permissions, ICurrentUser me, IClock clock,
    ConfigHistory history, ITenantCalendar calendar, CalendarCache cache, ITenantContext tenant) : IConfigRestorer
{
    public IReadOnlyList<string> Areas => [ConfigAreas.Calendar, ConfigAreas.Reminders];

    public async Task<CalendarDto> CalendarAsync(int? year, CancellationToken ct)
    {
        var cal = await db.Calendars.AsNoTracking().FirstOrDefaultAsync(ct) ?? new CalendarSettings();
        var all = await db.Holidays.AsNoTracking().OrderBy(h => h.DateFrom).ToListAsync(ct);
        // Default: this year, or next year once this year's holidays are all past (December planning).
        var today = calendar.Today;
        var y = year ?? (all.Any(h => h.Year == today.Year && h.DateTo >= today) || all.All(h => h.Year != today.Year + 1) ? today.Year : today.Year + 1);
        var list = new List<HolidayDto>();
        foreach (var h in all)
        {
            if (h.Year == y) list.Add(new HolidayDto(h.Id, h.NameEn, h.NameAr, h.DateFrom, h.DateTo, h.RecurringHijri, h.Year, false));
            else if (h.RecurringHijri && Project(h, y) is { } p) list.Add(new HolidayDto(h.Id, h.NameEn, h.NameAr, p.From, p.To, true, h.Year, true));
        }
        return new CalendarDto(cal.TimeZone, WorkingCalendar.DaysOf(cal.WorkingDays).Select(d => (int)d).ToList(), cal.Display,
            list.OrderBy(h => h.From).ToList(), y, cal.Version);
    }

    /// <summary>Where a Hijri-recurring holiday falls in a Gregorian year (first occurrence).</summary>
    private static (DateOnly From, DateOnly To)? Project(Holiday h, int year)
    {
        var rules = new WorkingCalendar(0b1111111, [new HolidayRule(h.DateFrom, h.DateTo, true)]);
        var len = h.DateTo.DayNumber - h.DateFrom.DayNumber;
        for (var d = new DateOnly(year, 1, 1); d.Year == year; d = d.AddDays(1))
            if (rules.IsHoliday(d) && !rules.IsHoliday(d.AddDays(-1))) return (d, d.AddDays(len));
        return null;
    }

    public async Task<CalendarDto> SaveCalendarAsync(SaveCalendarRequest req, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigDocuments);
        var errors = new Dictionary<string, string[]>();
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(req.TimeZone ?? "", out _)) errors["timeZone"] = ["unknown_time_zone"];
        if (req.WorkingDays is null || req.WorkingDays.Count == 0 || req.WorkingDays.Any(d => d is < 0 or > 6)) errors["workingDays"] = ["at least one day 0–6"];
        if (req.Display is not ("both" or "gregorian" or "hijri")) errors["display"] = ["both, gregorian or hijri"];
        Check.Throw(errors);
        await uow.ExecuteAsync(async c =>
        {
            var cal = await db.Calendars.FirstOrDefaultAsync(c);
            if (cal is null) { cal = new CalendarSettings(); db.Calendars.Add(cal); }
            ifMatch.Check(cal.Version);
            var before = await SnapshotAsync(cal, c);
            (cal.TimeZone, cal.WorkingDays, cal.Display) = (req.TimeZone!, WorkingCalendar.MaskOf(req.WorkingDays!.Distinct().Select(d => (DayOfWeek)d)), req.Display);
            var after = await SnapshotAsync(cal, c);
            if (JsonSerializer.Serialize(before) == JsonSerializer.Serialize(after)) return;
            await ChangedAsync(cal, before, after, "Working calendar updated", "عُدّل تقويم العمل", c);
        }, ct);
        cache.Invalidate(tenant.TenantId);
        return await CalendarAsync(null, ct);
    }

    public async Task<CalendarDto> AddHolidayAsync(CreateHolidayRequest req, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigDocuments);
        await AddHolidayCoreAsync(req, ct);
        return await CalendarAsync(req.From.Year, ct);
    }

    /// <summary>
    /// Adds a holiday, or replaces the one with <paramref name="existingId"/>, without the permission check (the importer). Same validation and
    /// config history as the admin page.
    /// </summary>
    internal async Task AddHolidayCoreAsync(CreateHolidayRequest req, CancellationToken ct, Guid? existingId = null)
    {
        var errors = new Dictionary<string, string[]>();
        Check.Names(req.NameEn, req.NameAr, errors);
        if (req.To < req.From) errors["to"] = ["before_from"];
        else if (req.To.DayNumber - req.From.DayNumber > 30) errors["to"] = ["max 31 days"];
        Check.Throw(errors);
        await uow.ExecuteAsync(async c =>
        {
            var cal = await db.Calendars.FirstOrDefaultAsync(c);
            if (cal is null) { cal = new CalendarSettings(); db.Calendars.Add(cal); }
            var before = await SnapshotAsync(cal, c);
            if (existingId is { } replaced && await db.Holidays.FirstOrDefaultAsync(x => x.Id == replaced, c) is { } old) db.Holidays.Remove(old);
            db.Holidays.Add(new Holiday
            {
                Id = Guid.CreateVersion7(), NameEn = req.NameEn.Trim(), NameAr = req.NameAr.Trim(), DateFrom = req.From, DateTo = req.To,
                RecurringHijri = req.RecurringHijri, Year = req.From.Year, CreatedAt = clock.UtcNow,
            });
            await db.SaveChangesAsync(c);
            await ChangedAsync(cal, before, await SnapshotAsync(cal, c), existingId is null ? $"Holiday {req.NameEn.Trim()} added" : $"Holiday {req.NameEn.Trim()} updated",
                existingId is null ? $"أُضيفت العطلة {req.NameAr.Trim()}" : $"عُدّلت العطلة {req.NameAr.Trim()}", c);
        }, ct);
        cache.Invalidate(tenant.TenantId);
    }

    public async Task<CalendarDto> DeleteHolidayAsync(Guid id, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigDocuments);
        var year = 0;
        await uow.ExecuteAsync(async c =>
        {
            var h = await db.Holidays.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException();
            var cal = await db.Calendars.FirstOrDefaultAsync(c);
            if (cal is null) { cal = new CalendarSettings(); db.Calendars.Add(cal); }
            year = h.Year;
            var before = await SnapshotAsync(cal, c);
            db.Holidays.Remove(h);
            await db.SaveChangesAsync(c);
            await ChangedAsync(cal, before, await SnapshotAsync(cal, c), $"Holiday {h.NameEn} removed", $"أُزيلت العطلة {h.NameAr}", c);
        }, ct);
        cache.Invalidate(tenant.TenantId);
        return await CalendarAsync(year, ct);
    }

    private async Task ChangedAsync(CalendarSettings cal, CalendarSnapshot before, CalendarSnapshot after, string en, string ar, CancellationToken ct)
    {
        cal.Version++;
        (cal.UpdatedBy, cal.UpdatedAt) = (me.UserId, clock.UtcNow);
        audit.Record("adm.calendar.changed", "adm.calendar", "calendar", before, after);
        outbox.Publish(new CalendarChanged(cal.Version));
        await history.RecordAsync(ConfigAreas.Calendar, "calendar", after, en, ar, ct);
    }

    private async Task<CalendarSnapshot> SnapshotAsync(CalendarSettings cal, CancellationToken ct)
    {
        var holidays = await db.Holidays.AsNoTracking().OrderBy(h => h.DateFrom).ThenBy(h => h.NameEn).ToListAsync(ct);
        return new CalendarSnapshot(cal.TimeZone, WorkingCalendar.DaysOf(cal.WorkingDays).Select(d => (int)d).ToList(), cal.Display,
            holidays.Select(h => new HolidaySnapshot(h.NameEn, h.NameAr, h.DateFrom, h.DateTo, h.RecurringHijri)).ToList());
    }

    public async Task<ComputeDto> ComputeAsync(DateOnly from, int addDays, bool workingDays, CancellationToken ct)
    {
        var d = await calendar.AddDaysAsync(from, addDays, workingDays, ct);
        return new ComputeDto(d, await calendar.IsWorkingDayAsync(d, ct), calendar.Format(d, "en"), calendar.Format(d, "ar"));
    }

    // ── Reminder policies ──

    public async Task<IReadOnlyList<ReminderPolicyDto>> PoliciesAsync(CancellationToken ct) =>
        (await db.ReminderPolicies.AsNoTracking().ToListAsync(ct))
            .OrderBy(p => Array.IndexOf(ReminderKinds.All, p.Kind))
            .Select(p => new ReminderPolicyDto(p.Kind, Steps(p), p.RepeatEveryDays, p.DefaultDueDays, p.CountWorkingDays, p.MaxMonths, p.Version)).ToList();

    public async Task<ReminderPolicyDto> SavePolicyAsync(string kind, SaveReminderPolicyRequest req, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigDocuments);
        if (!ReminderKinds.All.Contains(kind)) throw new NotFoundException("unknown_reminder_policy");
        var steps = (req.Steps ?? []).Select(s => new StepInput(s.OffsetDays, s.Anchor, s.Action, s.Target)).ToList();
        var errors = ReminderRules.Validate(steps, req.RepeatEveryDays, req.DefaultDueDays, req.MaxMonths);
        if (errors.Count > 0) throw new EpmsProblemException(422, "invalid_reminder_policy", errors);
        await uow.ExecuteAsync(async c =>
        {
            var row = await db.ReminderPolicies.FirstOrDefaultAsync(p => p.Kind == kind, c) ?? throw new NotFoundException("unknown_reminder_policy");
            ifMatch.Check(row.Version);
            var before = Snapshot(row);
            row.Steps = JsonSerializer.Serialize(Normalize(req.Steps ?? []), ConfigHistory.Json);
            (row.RepeatEveryDays, row.DefaultDueDays, row.CountWorkingDays, row.MaxMonths) = (req.RepeatEveryDays, req.DefaultDueDays, req.CountWorkingDays, req.MaxMonths);
            var after = Snapshot(row);
            if (JsonSerializer.Serialize(before) == JsonSerializer.Serialize(after)) return;
            row.Version++;
            (row.UpdatedBy, row.UpdatedAt) = (me.UserId, clock.UtcNow);
            audit.Record("adm.reminder_policy.changed", "adm.reminder_policy", kind, before, after);
            outbox.Publish(new ReminderPolicyChanged(kind, row.Version));
            await history.RecordAsync(ConfigAreas.Reminders, kind, after, $"Reminder rules updated ({Label(kind).En})", $"عُدّلت قواعد التذكير ({Label(kind).Ar})", c);
        }, ct);
        return (await PoliciesAsync(ct)).First(p => p.Kind == kind);
    }

    /// <summary>Dated preview of a draft rule set for the reminders screen; the same code schedules real reminders.</summary>
    public async Task<IReadOnlyList<ScheduledStepDto>> PreviewAsync(PreviewReminderRequest req, CancellationToken ct)
    {
        await calendar.GetAsync(ct); // warm the cache for the synchronous calls
        return Schedule(Normalize(req.Steps ?? []), req.RepeatEveryDays, req.CountWorkingDays, req.Due, calendar);
    }

    internal static IReadOnlyList<ScheduledStepDto> Schedule(IReadOnlyList<ReminderStep> steps, int? repeatEvery, bool workingDays, DateOnly due, ICalendar cal)
    {
        DateOnly At(int offset) => workingDays ? cal.AddWorkingDays(due, offset) : due.AddDays(offset);
        var list = steps.Select(s => new ScheduledStepDto(At(s.OffsetDays), s, false)).ToList();
        if (repeatEvery is { } every)
        {
            // "Then every N days" after the due date, until the last escalation (or 30 days when there is none).
            var until = steps.Where(s => s.Action != "remind").Select(s => s.OffsetDays).DefaultIfEmpty(30).Max();
            for (var o = every; o < until; o += every)
                list.Add(new ScheduledStepDto(At(o), new ReminderStep(o, "due", "remind", steps.FirstOrDefault(s => s.Action == "remind")?.Target ?? "assignee"), true));
        }
        return list.OrderBy(s => s.Date).ThenBy(s => s.Repeat).ToList();
    }

    private static List<ReminderStep> Normalize(IReadOnlyList<ReminderStep> steps) =>
        steps.Select(s => s with { Anchor = string.IsNullOrWhiteSpace(s.Anchor) ? "due" : s.Anchor }).OrderBy(s => s.OffsetDays).ThenBy(s => s.Action).ToList();

    internal static IReadOnlyList<ReminderStep> Steps(ReminderPolicyRow p) => JsonSerializer.Deserialize<List<ReminderStep>>(p.Steps, ConfigHistory.Json) ?? [];

    private static PolicySnapshot Snapshot(ReminderPolicyRow p) => new(Steps(p), p.RepeatEveryDays, p.DefaultDueDays, p.CountWorkingDays, p.MaxMonths);

    private static (string En, string Ar) Label(string kind) => kind switch
    {
        ReminderKinds.Attestation => ("attestation", "الإقرار"),
        ReminderKinds.Review => ("review", "المراجعة"),
        ReminderKinds.ApprovalSla => ("approval SLA", "مهل الاعتماد"),
        ReminderKinds.ExceptionExpiry => ("exception expiry", "انتهاء الاستثناءات"),
        _ => ("ownership transfer", "نقل الملكية"),
    };

    // ── Rollback ──

    public async Task RestoreAsync(string area, string objectKey, string? snapshot, CancellationToken ct)
    {
        if (area == ConfigAreas.Reminders)
        {
            var s = Snap.Read<PolicySnapshot>(snapshot) ?? throw new EpmsProblemException(409, "rollback_not_supported");
            var row = await db.ReminderPolicies.FirstOrDefaultAsync(p => p.Kind == objectKey, ct) ?? throw new NotFoundException();
            var before = Snapshot(row);
            row.Steps = JsonSerializer.Serialize(s.Steps, ConfigHistory.Json);
            (row.RepeatEveryDays, row.DefaultDueDays, row.CountWorkingDays, row.MaxMonths) = (s.RepeatEveryDays, s.DefaultDueDays, s.CountWorkingDays, s.MaxMonths);
            row.Version++;
            (row.UpdatedBy, row.UpdatedAt) = (me.UserId, clock.UtcNow);
            audit.Record("adm.reminder_policy.restored", "adm.reminder_policy", objectKey, before, s);
            outbox.Publish(new ReminderPolicyChanged(objectKey, row.Version));
            return;
        }
        var cs = Snap.Read<CalendarSnapshot>(snapshot) ?? throw new EpmsProblemException(409, "rollback_not_supported");
        var cal = await db.Calendars.FirstOrDefaultAsync(ct);
        if (cal is null) { cal = new CalendarSettings(); db.Calendars.Add(cal); }
        (cal.TimeZone, cal.WorkingDays, cal.Display) = (cs.TimeZone, WorkingCalendar.MaskOf(cs.WorkingDays.Select(d => (DayOfWeek)d)), cs.Display);
        db.Holidays.RemoveRange(await db.Holidays.ToListAsync(ct));
        foreach (var h in cs.Holidays)
            db.Holidays.Add(new Holiday { Id = Guid.CreateVersion7(), NameEn = h.NameEn, NameAr = h.NameAr, DateFrom = h.From, DateTo = h.To, RecurringHijri = h.RecurringHijri, Year = h.From.Year, CreatedAt = clock.UtcNow });
        cal.Version++;
        (cal.UpdatedBy, cal.UpdatedAt) = (me.UserId, clock.UtcNow);
        audit.Record("adm.calendar.restored", "adm.calendar", "calendar", null, cs);
        outbox.Publish(new CalendarChanged(cal.Version));
        cache.Invalidate(tenant.TenantId);
    }
}
