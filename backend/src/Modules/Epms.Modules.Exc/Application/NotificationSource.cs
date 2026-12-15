using Epms.Kernel.Security;
using Epms.Modules.Exc.Contracts;
using Epms.Modules.Exc.Infrastructure;
using Epms.Modules.Notifications.Contracts;
using Epms.Modules.Workflow.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Exc.Application;

/// <summary>
/// Exceptions as M07 notification objects (FS-M07-2): the title ("EXC-0048 Business class…") and the NTF-04 check per recipient, with
/// the same rule as the detail page: exceptions viewed with "all" scope, the requester, the document owner, or someone on the
/// approval route. Everyone else gets the generic sentence.
/// </summary>
internal sealed class ExceptionObjectSource(ExcDbContext db, IPrincipalResolver principals, IApprovalReader reader) : INotificationObjectSource
{
    public string ObjectType => "exception";

    public async Task<NotificationObjectInfo?> GetAsync(string id, CancellationToken ct)
    {
        var e = await db.Exceptions.AsNoTracking().FirstOrDefaultAsync(x => x.Code == id, ct);
        return e is null ? null : new NotificationObjectInfo($"{e.Code} {e.Title("en")}".Trim(), $"{e.Code} {e.Title("ar")}".Trim(),
            new Dictionary<string, string> { ["document.id"] = e.DocumentCode });
    }

    public async Task<bool> CanSeeTitleAsync(Guid userId, string id, CancellationToken ct) =>
        (await WhoCanSeeTitleAsync([userId], id, ct)).Contains(userId);

    public async Task<IReadOnlySet<Guid>> WhoCanSeeTitleAsync(IReadOnlyCollection<Guid> userIds, string id, CancellationToken ct)
    {
        var e = await db.Exceptions.AsNoTracking().FirstOrDefaultAsync(x => x.Code == id, ct);
        if (e is null || userIds.Count == 0) return new HashSet<Guid>();
        var route = e.WorkflowInstanceId is { } wf ? await reader.RouteAsync(wf, ct) : [];
        var onRoute = route.SelectMany(s => s.Tasks).SelectMany(t => t.DelegatedFrom is { } d ? [t.AssigneeId, d] : new[] { t.AssigneeId }).ToHashSet();
        var people = await principals.ResolveManyAsync(userIds, ct);
        return userIds.Where(u => people.TryGetValue(u, out var p) && p.Status == "active" && (
                u == e.RequesterId || u == e.DocumentOwnerId || onRoute.Contains(u)
                || (p.Permissions.TryGetValue(ExcPermissions.View, out var scopes) && scopes.Contains(Scope.All))))
            .ToHashSet();
    }

    public string Path(string id, string? action) => $"/exceptions/{Uri.EscapeDataString(id)}";
}
