using Epms.Kernel.Tasks;
using Epms.Kernel.Time;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Rev.Domain;
using Epms.Modules.Rev.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Rev.Application;

/// <summary>My Tasks "Review" items (M12): open review cycles of documents the user owns that still wait for an outcome.</summary>
internal sealed class ReviewTaskSource(RevDbContext db, IDocumentCatalogue docs, ICalendar calendar) : ITaskSource
{
    public string Type => TaskTypes.Review;

    public async Task<IReadOnlyList<TaskItem>> GetTasksAsync(TaskRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var open = await db.Cycles.AsNoTracking().Where(c => c.Status == CycleStatuses.Open && c.PendingOutcome == null)
            .Select(c => new { c.Id, c.DocumentId, c.DueDate, c.Stage }).ToListAsync(ct);
        if (open.Count == 0) return [];
        var documents = (await docs.GetManyAsync([.. open.Select(c => c.DocumentId)], ct))
            .Where(d => d.OwnerId == request.UserId && d.Status is DocumentStatuses.Published or DocumentStatuses.UnderRevision).ToDictionary(d => d.Id);
        var tz = calendar.TimeZone;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(request.Now, tz).DateTime);
        var items = new List<TaskItem>();
        foreach (var c in open)
        {
            if (!documents.TryGetValue(c.DocumentId, out var d)) continue;
            var end = c.DueDate.ToDateTime(new TimeOnly(23, 59), DateTimeKind.Unspecified);
            var due = new DateTimeOffset(end, tz.GetUtcOffset(end));
            var days = c.DueDate.DayNumber - today.DayNumber;
            var status = days < 0 ? TaskStatuses.Overdue : days <= ReviewDefaults.TaskDueSoonDays ? TaskStatuses.DueSoon : TaskStatuses.Open;
            items.Add(new TaskItem($"review:{c.Id}", TaskTypes.Review, c.Id, d.Code, d.Title("en"), d.TitleAr, d.CurrentVersionLabel is { } l ? $"v{l}" : null,
                d.CurrentVersionLabel is { } la ? $"v{la}" : null, due, status, "calendar-clock", status == TaskStatuses.Overdue ? "t-red" : "t-amber",
                $"/reviews?modal=outcome&cycle={c.Id}", "review"));
        }
        return items;
    }
}
