using Epms.Kernel.Data;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Rev.Domain;
using Epms.Modules.Rev.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Rev.Application;

/// <summary>
/// M13 §11: type rules for every tenant; for the demo tenant, a schedule per live document (from its seeded next review date), open cycles
/// with the milestones already past marked as handled (no messages at seed time), 12 months of completed reviews (88% on time, rising)
/// an active legal hold (Human Resources, labour case) and a released one.
/// </summary>
internal static class RevSeeder
{
    /// <summary>Owners may change the frequency of everything but policies (D-M13-3).</summary>
    private static readonly (string Type, bool OwnerOverride)[] Rules = [("POL", false), ("STD", true), ("PRC", true), ("GDL", true), ("FRM", true)];

    /// <summary>Completed reviews per month, oldest first: (on time, late). Running rate 70% → 88%.</summary>
    private static readonly (int OnTime, int Late)[] History = [(2, 1), (3, 1), (3, 1), (2, 0), (2, 0), (2, 0), (2, 0), (2, 0), (1, 0), (1, 0), (1, 0), (1, 0)];

    private const string RecentOverdueCode = "POL-LG-0006";
    private const int RecentOverdueDays = 6;

    public static async Task SeedAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        var db = sp.GetRequiredService<RevDbContext>();
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var now = sp.GetRequiredService<IClock>().UtcNow;
        if (!await db.TypeRules.AnyAsync(ct))
            await uow.ExecuteAsync(async c =>
            {
                foreach (var (type, owner) in Rules)
                    db.TypeRules.Add(new TypeRule { TypeCode = type, ArchiveAfterMonths = ReviewDefaults.ArchiveAfterMonths, OwnerOverride = owner, UpdatedAt = now });
                await db.SaveChangesAsync(c);
            }, ct);
        if (tenant.Slug != "nour" || await db.Schedules.AnyAsync(ct)) return;

        var docs = sp.GetRequiredService<IDocumentCatalogue>();
        var types = sp.GetRequiredService<IDocumentTypeCatalogue>();
        var calendar = sp.GetRequiredService<ITenantCalendar>();
        var policy = sp.GetRequiredService<IReminderPolicy>();
        var sweep = sp.GetRequiredService<SweepService>();
        var users = sp.GetRequiredService<IUserDirectory>();
        var lifecycle = sp.GetRequiredService<IDocumentLifecycle>();
        await calendar.GetAsync(ct);
        var today = calendar.Today;
        var all = await docs.GetManyAsync([.. await docs.ListIdsAsync(ct)], ct);
        var live = all.Where(d => d.Status is DocumentStatuses.Published or DocumentStatuses.UnderRevision && d.NextReviewDate is not null)
            .OrderBy(d => d.Code, StringComparer.Ordinal).ToList();
        var typeMonths = (await types.ListAsync(true, ct)).ToDictionary(t => t.Code, t => t.ReviewMonths);

        await uow.ExecuteAsync(async c =>
        {
            foreach (var d in live)
            {
                var tm = typeMonths.GetValueOrDefault(d.TypeCode, ReviewDefaults.MonthsPerYear);
                var months = d.ReviewFrequencyMonths is > 0 and var m ? m : tm;
                var next = d.NextReviewDate!.Value;
                // Demo: one review overdue by a few days, not escalated yet (M13 §11), whatever the day the seed runs.
                if (d.Code == RecentOverdueCode) { next = today.AddDays(-RecentOverdueDays); await lifecycle.SetReviewScheduleAsync(d.Id, months, next, c); }
                db.Schedules.Add(new ReviewSchedule { DocumentId = d.Id, FrequencyMonths = months, AnchorDate = next.AddMonths(-months), NextReviewDate = next,
                    FrequencySource = months == tm ? FrequencySources.TypeDefault : FrequencySources.Override, UpdatedAt = now });

                // Cycles that the sweep would have opened by now, with their past milestones handled.
                var milestones = (await policy.ScheduleAsync(ReminderKinds.Review, next, c)).Select(x => new ReviewMilestone(x.Date, x.Step.OffsetDays, x.Step.Action, x.Step.Target)).ToList();
                if (!ReviewRules.ShouldOpen(today, milestones, next)) continue;
                var reached = milestones.Where(x => x.Date <= today).ToList();
                var cycle = new ReviewCycle { Id = Guid.CreateVersion7(), DocumentId = d.Id, DueDate = next, OwnerIdAtOpen = d.OwnerId, OpenedAt = now.AddDays(-1) };
                cycle.Stage = ReviewRules.Advance(ReviewStages.None, reached);
                cycle.StageRank = ReviewStages.Rank(cycle.Stage);
                if (reached.Any(x => x.IsEscalation)) cycle.EscalatedTo = [.. await sweep.EscalationTargetsAsync(d, c)];
                db.Cycles.Add(cycle);
                foreach (var x in reached)
                    foreach (var to in x.IsEscalation ? cycle.EscalatedTo : [d.OwnerId])
                        db.Reminders.Add(new ReminderLog { IdempotencyKey = $"{cycle.Id:N}:{x.Stage}:{to:N}", CycleId = cycle.Id, Stage = x.Stage, RecipientId = to,
                            Kind = x.IsEscalation ? ReminderKindsLog.Escalation : ReminderKindsLog.Reminder, OnDay = x.Date, SentAt = now.AddDays(-1) });
            }

            // Completed reviews over the last 12 months (the "Reviewed on time" KPI and its sparkline).
            var pool = live.Where(d => d.Status == DocumentStatuses.Published).ToList();
            var k = 0;
            for (var month = 0; month < History.Length; month++)
            {
                var first = new DateOnly(today.Year, today.Month, 1).AddMonths(month - History.Length + 1);
                var (onTime, late) = History[month];
                for (var i = 0; i < onTime + late; i++, k++)
                {
                    var d = pool[k % pool.Count];
                    // Late ones first in the month, decided within it, so every point of the running rate only moves up.
                    var isLate = i < late;
                    var due = first.AddDays(Math.Min(2 + (i * 6), 25));
                    var decided = isLate ? due.AddDays(12) : due.AddDays(-1);
                    if (decided > today) decided = today;
                    var at = new DateTimeOffset(decided.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero);
                    db.Cycles.Add(new ReviewCycle
                    {
                        Id = Guid.CreateVersion7(), DocumentId = d.Id, DueDate = due, Status = CycleStatuses.Completed, Stage = isLate ? ReviewStages.Escalated : ReviewStages.Due,
                        StageRank = ReviewStages.Rank(isLate ? ReviewStages.Escalated : ReviewStages.Due), OwnerIdAtOpen = d.OwnerId, OpenedAt = at.AddDays(-80),
                        Outcome = k % 5 == 3 ? Outcomes.Minor : Outcomes.NoChange, Notes = k % 5 == 3 ? null : "Still accurate; no changes needed.",
                        DecidedBy = d.OwnerId, DecidedAt = at, CompletedAt = at,
                    });
                }
            }
            await db.SaveChangesAsync(c);
        }, ct);

        // Legal holds for the legal-holds screen (M13 §11): one active, one released in history.
        var omar = (await users.FindAsync("omar.alzahrani@nour.example", 1, ct)).FirstOrDefault()?.Id;
        if (omar is { } compliance)
            await uow.ExecuteAsync(async c =>
            {
                db.Holds.Add(new LegalHold
                {
                    Id = Guid.CreateVersion7(), NameEn = "Vendor contract dispute 2025", NameAr = "نزاع عقد المورد 2025", MatterRef = "LIT-2025-014",
                    ScopeType = HoldScopes.OrgUnit, ScopeRef = "PRC", Reason = "Preserve procurement records during the vendor dispute.",
                    PlacedBy = compliance, PlacedAt = now.AddMonths(-9), ReleasedBy = compliance, ReleasedAt = now.AddMonths(-2),
                    ReleaseReason = "Dispute settled; records no longer need preserving.",
                });
                // Active: a labour case over the HR department's records (no HR version is due for archiving or purging in the seed).
                db.Holds.Add(new LegalHold
                {
                    Id = Guid.CreateVersion7(), NameEn = "Labour case — HR policies", NameAr = "قضية عمالية — سياسات الموارد البشرية", MatterRef = "LGL-2026-022",
                    ScopeType = HoldScopes.OrgUnit, ScopeRef = "HR", Reason = "Preserve every HR policy version cited in the labour court case.",
                    PlacedBy = compliance, PlacedAt = now.AddMonths(-4),
                });
                await db.SaveChangesAsync(c);
            }, ct);
    }
}
