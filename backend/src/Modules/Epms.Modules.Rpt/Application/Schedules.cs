using System.Globalization;
using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Notifications;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Rpt.Contracts;
using Epms.Modules.Rpt.Domain;
using Epms.Modules.Rpt.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Epms.Modules.Rpt.Application;

public sealed record ScheduleRequest(Guid? ReportId, string? Section, string Cadence, int? Weekday, int? DayOfMonth, string At, string Format,
    IReadOnlyList<Guid>? Users, IReadOnlyList<Guid>? Groups, bool? Active);
public sealed record RecipientDto(string Kind, Guid Id, string Name, string? Detail);
public sealed record ScheduleDto(Guid Id, Guid? ReportId, string? Section, string Target, string Cadence, int? Weekday, int? DayOfMonth, string At, string Timezone,
    string Format, IReadOnlyList<RecipientDto> Recipients, bool Active, DateTimeOffset NextRunAt, DateTimeOffset? LastRunAt, string? LastStatus);
public sealed record RunResult(Guid ScheduleId, string Window, int Sent, int Skipped, int Failed);

/// <summary>
/// Scheduled e-mail delivery (RPT-02). Recipients are people and groups who may view the target: dashboards need a dashboard scope (all, team,
/// own documents), analytics sections need rpt.view all, saved reports any dataset scope. A person who can't is refused at save (422
/// recipient_not_permitted); group members who can't are skipped at delivery. Each recipient gets a render in their own scope and language.
/// </summary>
internal sealed class Schedules(RptDbContext db, RptAccess access, IUserDirectory users, IOrgDirectory org, ICalendar calendar, IAuditWriter audit,
    IUnitOfWork uow, IClock clock)
{
    public static ScheduleSummaryDto Summary(ReportSchedule s) => new(s.Id, s.Cadence, s.Weekday, s.DayOfMonth, s.AtTime.ToString("HH:mm", CultureInfo.InvariantCulture),
        s.Format, s.Active, s.RecipientUsers.Length + s.RecipientGroups.Length, s.NextRunAt, s.LastRunAt, s.LastStatus);

    /// <summary>The rpt.view scopes that open a target.</summary>
    public static string[] ScopesFor(Guid? reportId, string? section) => reportId is not null
        ? [Scope.All, Scope.Team, Scope.OwnDocs, Scope.Own]
        : section == "dashboard" ? [Scope.All, Scope.Team, Scope.OwnDocs] : [Scope.All];

    public async Task<IReadOnlyList<ScheduleDto>> ListAsync(CancellationToken ct)
    {
        if (!access.CanSchedule && !access.CanAnalytics) throw new ForbiddenException();
        var list = await db.Schedules.AsNoTracking().OrderBy(s => s.CreatedAt).ToListAsync(ct);
        var result = new List<ScheduleDto>();
        foreach (var s in list) result.Add(await DtoAsync(s, ct));
        return result;
    }

    private async Task<ScheduleDto> DtoAsync(ReportSchedule s, CancellationToken ct)
    {
        var people = await users.GetManyAsync(s.RecipientUsers, ct);
        var groups = (await org.GroupsAsync(ct)).Where(g => s.RecipientGroups.Contains(g.Id));
        var lang = access.Language;
        var recipients = people.Select(u => new RecipientDto("user", u.Id, u.DisplayName(lang), u.Email))
            .Concat(groups.Select(g => new RecipientDto("group", g.Id, lang == "ar" ? g.NameAr : g.NameEn, null))).ToList();
        return new ScheduleDto(s.Id, s.ReportId, s.DashboardSection, s.ReportId is { } r ? $"report:{r}" : s.DashboardSection == "dashboard" ? "dashboard" : $"analytics:{s.DashboardSection}",
            s.Cadence, s.Weekday, s.DayOfMonth, s.AtTime.ToString("HH:mm", CultureInfo.InvariantCulture), s.Timezone, s.Format, recipients, s.Active, s.NextRunAt, s.LastRunAt, s.LastStatus);
    }

    private async Task ValidateAsync(ScheduleRequest b, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if ((b.ReportId is null) == string.IsNullOrWhiteSpace(b.Section)) errors["target"] = ["target_required"];
        if (b.Section is { } sec && sec != "dashboard" && !AnalyticsQueries.Sections.Contains(sec)) errors["section"] = ["section_invalid"];
        if (b.Cadence is not (Cadence.Weekly or Cadence.Monthly)) errors["cadence"] = ["cadence_invalid"];
        if (b.Cadence == Cadence.Weekly && b.Weekday is not (>= 0 and <= 6)) errors["weekday"] = ["weekday_invalid"];
        if (b.Cadence == Cadence.Monthly && b.DayOfMonth is not (>= 1 and <= 28)) errors["dayOfMonth"] = ["day_invalid"];
        if (!TimeOnly.TryParseExact(b.At, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) errors["at"] = ["time_invalid"];
        if (!ExportService.Formats.Contains(b.Format)) errors["format"] = ["format_invalid"];
        if ((b.Users?.Count ?? 0) + (b.Groups?.Count ?? 0) == 0) errors["recipients"] = ["recipients_required"];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        if (b.ReportId is { } rid && !await db.Reports.AnyAsync(r => r.Id == rid, ct)) throw new NotFoundException("report_not_found");

        var allowed = ScopesFor(b.ReportId, b.Section);
        var grants = await users.ScopesByPermissionAsync(RptPermissions.View, ct);
        bool May(Guid id) => grants.TryGetValue(id, out var s) && s.Overlaps(allowed);
        if (b.Users?.Any(u => !May(u)) == true) throw new EpmsProblemException(422, "recipient_not_permitted");
        var groups = (await org.GroupsAsync(ct)).Select(g => g.Id).ToHashSet();
        foreach (var g in b.Groups ?? [])
        {
            if (!groups.Contains(g)) throw new NotFoundException("group_not_found");
            if (!(await org.GroupMembersAsync(g, ct)).Any(May)) throw new EpmsProblemException(422, "recipient_not_permitted");
        }
    }

    public async Task<ScheduleDto> CreateAsync(ScheduleRequest b, CancellationToken ct)
    {
        if (!access.CanSchedule) throw new ForbiddenException();
        await ValidateAsync(b, ct);
        var at = TimeOnly.ParseExact(b.At, "HH:mm", CultureInfo.InvariantCulture);
        var s = new ReportSchedule
        {
            Id = Guid.CreateVersion7(), ReportId = b.ReportId, DashboardSection = b.ReportId is null ? b.Section : null, Cadence = b.Cadence,
            Weekday = b.Cadence == Cadence.Weekly ? (short?)b.Weekday : null, DayOfMonth = b.Cadence == Cadence.Monthly ? (short?)b.DayOfMonth : null, AtTime = at,
            Timezone = calendar.TimeZone.Id, Format = b.Format, RecipientUsers = [.. (b.Users ?? []).Distinct()], RecipientGroups = [.. (b.Groups ?? []).Distinct()],
            Active = b.Active ?? true, CreatedBy = access.Me, CreatedAt = clock.UtcNow,
        };
        s.NextRunAt = Cadence.NextRun(s.Cadence, s.Weekday, s.DayOfMonth, at, calendar.TimeZone, clock.UtcNow);
        await uow.ExecuteAsync(async c =>
        {
            // One schedule per saved report (the Reports list shows it as the report's schedule chip).
            if (s.ReportId is { } rid) await db.Schedules.Where(x => x.ReportId == rid).ExecuteDeleteAsync(c);
            db.Schedules.Add(s);
            audit.Record("report.schedule.created", "report_schedule", s.Id.ToString(),
                after: new { s.ReportId, s.DashboardSection, s.Cadence, s.Weekday, s.DayOfMonth, at = b.At, s.Format, users = s.RecipientUsers.Length, groups = s.RecipientGroups.Length });
        }, ct);
        return await DtoAsync(s, ct);
    }

    public async Task<ScheduleDto> UpdateAsync(Guid id, ScheduleRequest b, CancellationToken ct)
    {
        if (!access.CanSchedule) throw new ForbiddenException();
        await ValidateAsync(b, ct);
        ReportSchedule? s = null;
        await uow.ExecuteAsync(async c =>
        {
            s = await db.Schedules.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException("schedule_not_found");
            var at = TimeOnly.ParseExact(b.At, "HH:mm", CultureInfo.InvariantCulture);
            (s.Cadence, s.Weekday, s.DayOfMonth, s.AtTime, s.Format) = (b.Cadence, b.Cadence == Cadence.Weekly ? (short?)b.Weekday : null,
                b.Cadence == Cadence.Monthly ? (short?)b.DayOfMonth : null, at, b.Format);
            (s.RecipientUsers, s.RecipientGroups, s.Active) = ([.. (b.Users ?? []).Distinct()], [.. (b.Groups ?? []).Distinct()], b.Active ?? s.Active);
            s.NextRunAt = Cadence.NextRun(s.Cadence, s.Weekday, s.DayOfMonth, at, TimeZoneInfo.FindSystemTimeZoneById(s.Timezone), clock.UtcNow);
            audit.Record("report.schedule.updated", "report_schedule", id.ToString(), after: new { s.Cadence, s.Format, s.Active });
        }, ct);
        return await DtoAsync(s!, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        if (!access.CanSchedule) throw new ForbiddenException();
        await uow.ExecuteAsync(async c =>
        {
            var s = await db.Schedules.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException("schedule_not_found");
            db.Schedules.Remove(s);
            audit.Record("report.schedule.deleted", "report_schedule", id.ToString());
        }, ct);
    }

    /// <summary>Recipient picker: people who hold a scope that opens the target, and groups (members without one are skipped at delivery).</summary>
    public async Task<IReadOnlyList<RecipientDto>> RecipientsAsync(string? q, Guid? reportId, string? section, CancellationToken ct)
    {
        if (!access.CanSchedule) throw new ForbiddenException();
        var allowed = ScopesFor(reportId, section);
        var grants = await users.ScopesByPermissionAsync(RptPermissions.View, ct);
        var ids = grants.Where(g => g.Value.Overlaps(allowed)).Select(g => g.Key).ToList();
        var lang = access.Language;
        var people = (await users.GetManyAsync(ids, ct)).Where(u => string.IsNullOrWhiteSpace(q) || u.NameEn.Contains(q, StringComparison.OrdinalIgnoreCase)
            || (u.NameAr?.Contains(q, StringComparison.Ordinal) ?? false) || u.Email.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderBy(u => u.DisplayName(lang), StringComparer.Ordinal).Take(50).Select(u => new RecipientDto("user", u.Id, u.DisplayName(lang), u.Email));
        var groups = (await org.GroupsAsync(ct)).Where(g => g.Active && (string.IsNullOrWhiteSpace(q) || g.NameEn.Contains(q, StringComparison.OrdinalIgnoreCase)
            || g.NameAr.Contains(q, StringComparison.Ordinal))).Select(g => new RecipientDto("group", g.Id, lang == "ar" ? g.NameAr : g.NameEn, null));
        return [.. groups, .. people];
    }
}

/// <summary>
/// rpt.schedule-runner (every 5 minutes): runs due schedules in the tenant's time zone. One delivery per (schedule, run window, recipient), so a
/// re-run of the same window sends nothing twice (SDC-07). Each recipient's file is rendered as them (scope + language), stored as their export
/// (7 days), and announced through M07 with the report name and period only (SDC-13); the file is behind the link.
/// </summary>
internal sealed class ScheduleRunner(RptDbContext db, IOrgDirectory org, IUserDirectory users, RunAs runAs, IUnitOfWork uow, IOutbox outbox, ITenantContext tenant,
    IClock clock, ILogger<ScheduleRunner> log)
{
    public async Task<IReadOnlyList<RunResult>> RunDueAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        var due = await db.Schedules.AsNoTracking().Where(s => s.Active && s.NextRunAt <= now).OrderBy(s => s.NextRunAt).Take(50).ToListAsync(ct);
        var results = new List<RunResult>();
        foreach (var s in due) results.Add(await RunAsync(s.Id, Cadence.Window(s.NextRunAt), advance: true, ct));
        return results;
    }

    public async Task<RunResult> RunAsync(Guid scheduleId, string window, bool advance, CancellationToken ct)
    {
        var s = await db.Schedules.AsNoTracking().FirstOrDefaultAsync(x => x.Id == scheduleId, ct) ?? throw new NotFoundException("schedule_not_found");
        var report = s.ReportId is { } rid ? await db.Reports.AsNoTracking().FirstOrDefaultAsync(r => r.Id == rid, ct) : null;
        var target = report is not null ? $"report:{report.Id}" : s.DashboardSection == "dashboard" ? "dashboard" : $"analytics:{s.DashboardSection}";
        var recipients = new HashSet<Guid>(s.RecipientUsers);
        foreach (var g in s.RecipientGroups) foreach (var m in await org.GroupMembersAsync(g, ct)) recipients.Add(m);
        var done = (await db.Runs.AsNoTracking().Where(r => r.ScheduleId == s.Id && r.RunWindow == window).Select(r => r.RecipientId).ToListAsync(ct)).ToHashSet();
        var allowed = Schedules.ScopesFor(s.ReportId, s.DashboardSection);
        var grants = await users.ScopesByPermissionAsync(RptPermissions.View, ct);
        var profiles = (await users.GetManyAsync(recipients.ToList(), ct)).ToDictionary(u => u.Id);
        var fallback = tenant.Tenant?.DefaultLanguage == "ar" ? "ar" : "en";
        int sent = 0, skipped = 0, failed = 0;
        var delivered = new List<Guid>();
        foreach (var userId in recipients.Where(r => !done.Contains(r)))
        {
            var lang = profiles.GetValueOrDefault(userId)?.PreferredLanguage is "ar" or "en" ? profiles[userId].PreferredLanguage! : fallback;
            var status = "skipped";
            Guid? fileId = null;
            var rows = 0;
            if (grants.TryGetValue(userId, out var held) && held.Overlaps(allowed))
            {
                try
                {
                    var outcome = await runAs.ExecuteAsync(userId, "rpt.schedule-runner", async sp =>
                    {
                        var job = new ExportJob
                        {
                            Id = Guid.CreateVersion7(), RequestedBy = userId, Target = target, Format = s.Format, Status = "running", CreatedAt = clock.UtcNow,
                            ExpiresAt = clock.UtcNow + ExportService.Keep,
                            Params = JsonSerializer.Serialize(new ExportParams("30d", null, null, null, lang), JsonSerializerOptions.Web),
                        };
                        var file = await ExportJobRunner.RenderAsync(sp, job, JsonSerializer.Deserialize<ExportParams>(job.Params, JsonSerializerOptions.Web)!, ct);
                        var name = report?.Name(lang) ?? ExportText.Get(s.DashboardSection == "dashboard" ? "dashboard" : "a." + s.DashboardSection, lang);
                        var period = ExportText.Get("p.30d", lang);
                        var rdb = sp.GetRequiredService<RptDbContext>();
                        await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(async c =>
                        {
                            job.Status = "ready"; job.FileId = file.FileId; job.FileName = file.Name; job.RowCount = file.Rows; job.CompletedAt = clock.UtcNow;
                            rdb.Exports.Add(job);
                            await sp.GetRequiredService<INotifier>().RaiseAsync(new NotificationRequest("report.delivered", [userId],
                                new NotificationObject("report_export", job.Id.ToString()),
                                new Dictionary<string, string> { ["report.name"] = name, ["period"] = period }, $"rpt-schedule:{s.Id}:{window}:{userId}"), c);
                        }, ct);
                        return file;
                    }, ct);
                    if (outcome is not null) { status = "sent"; fileId = outcome.FileId; rows = outcome.Rows; }
                }
                catch (EpmsProblemException e)
                {
                    status = "failed";
                    log.LogWarning("Scheduled report {ScheduleId} failed for a recipient: {Code}", s.Id, e.Code);
                }
            }
            await uow.ExecuteAsync(async c =>
            {
                db.Runs.Add(new ScheduleRun { ScheduleId = s.Id, RunWindow = window, RecipientId = userId, Status = status, FileId = fileId, RowCount = rows, Language = lang, At = clock.UtcNow });
                await Task.CompletedTask;
            }, ct);
            if (status == "sent") { sent++; delivered.Add(userId); } else if (status == "skipped") skipped++; else failed++;
        }
        await uow.ExecuteAsync(async c =>
        {
            var row = await db.Schedules.FirstAsync(x => x.Id == s.Id, c);
            row.LastRunAt = clock.UtcNow;
            row.LastStatus = failed > 0 ? "partial" : "ok";
            if (advance) row.NextRunAt = Cadence.NextRun(row.Cadence, row.Weekday, row.DayOfMonth, row.AtTime, TimeZoneInfo.FindSystemTimeZoneById(row.Timezone), clock.UtcNow);
            if (delivered.Count > 0) outbox.Publish(new ScheduledReportDelivered(s.Id, s.ReportId, s.DashboardSection, delivered));
        }, ct);
        return new RunResult(s.Id, window, sent, skipped, failed);
    }
}

/// <summary>Job "rpt.schedule-runner".</summary>
internal sealed class ScheduleRunnerJob(ScheduleRunner runner) : ITenantJob
{
    public Task RunAsync(TenantJobContext context, CancellationToken ct) => runner.RunDueAsync(ct);
}
