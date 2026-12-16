using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Imports;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Adm.Domain;
using Epms.Modules.Adm.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Adm.Application;

/// <summary>ADM-10: one history entry per M02 import, summarising what it changed (rows also have their own versions). Not restorable.</summary>
public sealed class ImportCompletedHistoryHandler(ConfigHistory history) : IIntegrationEventHandler<ImportCompleted>
{
    private static readonly Dictionary<string, (string Area, string En, string Ar)> Areas = new()
    {
        ["adm.org_units"] = (ConfigAreas.Org, "Org units", "الوحدات التنظيمية"),
        ["adm.locations"] = (ConfigAreas.Org, "Locations", "المواقع"),
        ["adm.job_titles"] = (ConfigAreas.Org, "Job titles", "المسميات الوظيفية"),
        ["adm.groups"] = (ConfigAreas.Org, "Groups", "المجموعات"),
        ["adm.taxonomy"] = (ConfigAreas.Taxonomy, "Categories and tags", "الفئات والوسوم"),
    };

    public async Task HandleAsync(ImportCompleted evt, CancellationToken ct)
    {
        if (!Areas.TryGetValue(evt.ImporterKey, out var a) || evt.Created + evt.Updated == 0) return;
        await history.RecordExternalAsync(a.Area, $"import:{evt.ImportId}",
            new { importId = evt.ImportId, importer = evt.ImporterKey, created = evt.Created, updated = evt.Updated, failed = evt.Failed },
            $"{a.En} imported: {evt.Created} added, {evt.Updated} updated", $"استيراد {a.Ar}: أُضيف {evt.Created} وعُدّل {evt.Updated}", ct);
    }
}

/// <summary>
/// When a unit head leaves, the unit is marked "head vacant" so approvals route to the next head up (BR-12), and the organisation
/// administrators (config.org) are told to name a new head (G-M02-3).
/// </summary>
public sealed class HeadDeactivatedHandler(AdmDbContext db, IUnitOfWork uow, IAuditWriter audit, IOutbox outbox, IClock clock, IUserDirectory users,
    Epms.Kernel.Notifications.INotifier notifier) : IIntegrationEventHandler<UserDeactivated>
{
    public Task HandleAsync(UserDeactivated evt, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        var units = await db.OrgUnits.Where(u => u.HeadUserId == evt.UserId && !u.HeadVacant).ToListAsync(c);
        if (units.Count == 0) return;
        var admins = (await users.ListByPermissionAsync(AdmPermissions.ConfigOrg, c)).Select(u => u.Id).Where(id => id != evt.UserId).Distinct().ToList();
        var head = await users.GetAsync(evt.UserId, c);
        foreach (var u in units)
        {
            (u.HeadVacant, u.UpdatedAt) = (true, clock.UtcNow);
            u.Version++;
            audit.Record("adm.org_unit.head_vacant", "adm.org_unit", u.Id.ToString(), new { head = evt.UserId }, new { headVacant = true, reason = evt.Reason });
            outbox.Publish(new OrgUnitChanged(u.Id, u.Code, "head_vacant"));
            if (admins.Count > 0)
                await notifier.RaiseAsync(new Epms.Kernel.Notifications.NotificationRequest("org.head_vacant", admins, new Epms.Kernel.Notifications.NotificationObject("org_unit", u.Code),
                    new Dictionary<string, string>
                    {
                        ["unit.code"] = u.Code, ["unit.name"] = u.NameEn, ["unit.name_ar"] = u.NameAr,
                        ["head.name"] = head?.NameEn ?? "", ["head.name_ar"] = head?.NameAr ?? head?.NameEn ?? "",
                    }, $"adm:{u.Id:N}:head_vacant:{evt.UserId:N}"), c);
        }
    }, ct);
}

/// <summary>Security policy changes (M01) appear in the configuration history as read-only entries.</summary>
public sealed class SecurityPolicyHistoryHandler(ConfigHistory history) : IIntegrationEventHandler<SecurityPolicyChanged>
{
    public Task HandleAsync(SecurityPolicyChanged evt, CancellationToken ct) =>
        history.RecordExternalAsync(ConfigAreas.Security, evt.Policy, new { policy = evt.Policy, fields = evt.Fields.OrderBy(f => f).ToList() },
            $"Security policy changed: {string.Join(", ", evt.Fields)}", $"تغيّرت سياسة الأمان: {string.Join("، ", evt.Fields)}", ct);
}
