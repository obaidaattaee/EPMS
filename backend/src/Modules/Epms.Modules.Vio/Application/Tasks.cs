using Epms.Kernel.Flags;
using Epms.Kernel.Tasks;
using Epms.Modules.Vio.Contracts;
using Epms.Modules.Vio.Domain;
using Epms.Modules.Vio.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Vio.Application;

/// <summary>
/// My Tasks "Cases" items (G-M16-4): new speak-up cases to triage, and open cases the user investigates. Read under the user's own case
/// visibility (the case-team RLS), so only cases the investigator may open appear; the description never leaves the case page.
/// </summary>
internal sealed class CaseTaskSource(VioDbContext db, VioScope scope, IFeatureFlags flags) : ITaskSource
{
    public string Type => TaskTypes.Case;

    public async Task<IReadOnlyList<TaskItem>> GetTasksAsync(TaskRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!request.Has(VioPermissions.ManageCases) || !await flags.IsEnabledAsync(VioFlags.Violations, ct)) return [];
        var me = request.UserId;
        return await scope.AsUserAsync<IReadOnlyList<TaskItem>>(me, async c =>
        {
            var rows = await db.Cases.AsNoTracking()
                .Where(x => x.Status == CaseStatus.New || ((x.Status == CaseStatus.Triage || x.Status == CaseStatus.Investigating) && x.InvestigatorId == me))
                .OrderBy(x => x.OpenedAt).Take(200).Select(x => new { x.Id, x.Ref, x.Status, x.CategoryId, x.OpenedAt }).ToListAsync(c);
            if (rows.Count == 0) return [];
            var cats = await db.Categories.AsNoTracking().ToDictionaryAsync(x => x.Id, c);
            return rows.Select(x =>
            {
                var cat = cats.GetValueOrDefault(x.CategoryId);
                var triage = x.Status == CaseStatus.New;  // the web labels the row from the type and the status
                // A new case waiting more than two days for triage is shown as overdue.
                var status = triage && request.Now - x.OpenedAt > TimeSpan.FromDays(2) ? TaskStatuses.Overdue : TaskStatuses.Open;
                return new TaskItem($"case:{x.Id}", TaskTypes.Case, x.Id, x.Ref, cat?.NameEn ?? x.Ref, cat?.NameAr,
                    null, null, null, status, triage ? "shield-alert" : "search",
                    status == TaskStatuses.Overdue ? "t-red" : "t-violet", $"/cases/{x.Ref}", "review");
            }).ToList();
        }, ct);
    }
}
