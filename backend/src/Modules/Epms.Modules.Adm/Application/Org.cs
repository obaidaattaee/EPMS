using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Adm.Domain;
using Epms.Modules.Adm.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Adm.Application;

public sealed record OrgUnitDto(Guid Id, string Code, string NameEn, string NameAr, Guid? ParentId, string? ParentCode, Guid? HeadUserId,
    string? HeadNameEn, string? HeadNameAr, bool HeadVacant, int People, string Source, bool Active, int Sort, long Version);
public sealed record OrgPersonDto(Guid Id, string NameEn, string? NameAr, string Initials, string AvatarColor, string? JobTitleEn, string? JobTitleAr);
public sealed record OrgUnitDetailDto(OrgUnitDto Unit, OrgPersonDto? Head, int People, IReadOnlyList<OrgPersonDto> Members, int Children, int Documents);
public sealed record SaveOrgUnitRequest(string Code, string NameEn, string NameAr, Guid? ParentId, Guid? HeadUserId, int? Sort = null);

public sealed record LocationDto(Guid Id, string NameEn, string NameAr, string? City, string? Country, string? TimeZone, int People, string Source, bool Active, long Version);
public sealed record SaveLocationRequest(string NameEn, string NameAr, string? City, string? Country, string? TimeZone);
public sealed record JobTitleDto(Guid Id, string NameEn, string NameAr, int People, string Source, bool Active, long Version);
public sealed record SaveJobTitleRequest(string NameEn, string NameAr);

public sealed record GroupRule(IReadOnlyList<string>? OrgUnitCodes, IReadOnlyList<Guid>? LocationIds, IReadOnlyList<string>? JobTitles,
    IReadOnlyList<string>? EmploymentTypes);
public sealed record GroupDto(Guid Id, string NameEn, string NameAr, string Kind, GroupRule? Rule, int Members, string Source, bool Active, long Version);
public sealed record GroupDetailDto(GroupDto Group, IReadOnlyList<OrgPersonDto> Members);
public sealed record SaveGroupRequest(string NameEn, string NameAr, string Kind, GroupRule? Rule);
public sealed record GroupMembersRequest(IReadOnlyList<Guid>? Add, IReadOnlyList<Guid>? Remove);
public sealed record OrgStatsDto(int ActiveUsers, int Units, int Locations, int JobTitles, int Groups, DateTimeOffset? LastHrSync);

internal sealed record UnitSnapshot(string Code, string NameEn, string NameAr, string? ParentCode, Guid? HeadUserId, bool Active, int Sort);
internal sealed record NamedSnapshot(string NameEn, string NameAr, string? City, string? Country, string? TimeZone, bool Active);
internal sealed record GroupSnapshot(string NameEn, string NameAr, string Kind, GroupRule? Rule, IReadOnlyList<Guid> Members, bool Active);

/// <summary>Org units, locations, job titles and groups (ADM-01, M02 §7.1). Writes need config.org; reads of names are open to every user.</summary>
public sealed class OrgHandlers(
    AdmDbContext db, IUnitOfWork uow, IAuditWriter audit, IOutbox outbox, IPermissionService permissions, ICurrentUser me, IClock clock,
    ConfigHistory history, IUserDirectory users, IUserOrgCache userOrg, IEnumerable<IConfigUsageCounter> usage) : IConfigRestorer
{
    public IReadOnlyList<string> Areas => [ConfigAreas.Org];

    // ── Reads ──

    public async Task<OrgStatsDto> StatsAsync(CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigOrg);
        var counts = await users.CountsAsync(ct);
        return new OrgStatsDto(counts.Active, await db.OrgUnits.CountAsync(u => u.Active, ct), await db.Locations.CountAsync(l => l.Active, ct),
            await db.JobTitles.CountAsync(t => t.Active, ct), await db.Groups.CountAsync(g => g.Active, ct), null);
    }

    public async Task<IReadOnlyList<OrgUnitDto>> UnitsAsync(bool includeInactive, CancellationToken ct)
    {
        var admin = permissions.Has(AdmPermissions.ConfigOrg);
        var units = await db.OrgUnits.AsNoTracking().Where(u => includeInactive && admin || u.Active).OrderBy(u => u.Sort).ThenBy(u => u.NameEn).ToListAsync(ct);
        if (!admin) return units.Select(u => ToDto(u, units, null, 0)).ToList(); // names only for everyone else
        var counts = await users.CountsAsync(ct);
        var heads = (await users.GetManyAsync(units.Where(u => u.HeadUserId != null).Select(u => u.HeadUserId!.Value).ToList(), ct)).ToDictionary(h => h.Id);
        return units.Select(u => ToDto(u, units, u.HeadUserId is { } h ? heads.GetValueOrDefault(h) : null, counts.ByOrgUnitCode.GetValueOrDefault(u.Code))).ToList();
    }

    public async Task<OrgUnitDetailDto> UnitAsync(Guid id, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigOrg);
        var all = await db.OrgUnits.AsNoTracking().ToListAsync(ct);
        var u = all.FirstOrDefault(x => x.Id == id) ?? throw new NotFoundException();
        var members = await users.ListByOrgUnitAsync(u.Code, ct);
        var head = u.HeadUserId is { } h ? await users.GetAsync(h, ct) : null;
        var docs = (await UsageAsync(ct)).DocumentsByOrgUnit.GetValueOrDefault(u.Code);
        return new OrgUnitDetailDto(ToDto(u, all, head, members.Count), head is null ? null : Person(head), members.Count,
            members.Take(12).Select(Person).ToList(), all.Count(x => x.ParentId == u.Id && x.Active), docs);
    }

    // ── Units ──

    public async Task<OrgUnitDto> CreateUnitAsync(SaveOrgUnitRequest req, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigOrg);
        var unit = await uow.ExecuteAsync(c => SaveUnitAsync(null, req, OrgSources.Manual, IfMatch.Any, c), ct);
        return (await UnitsAsync(true, ct)).First(u => u.Id == unit.Id);
    }

    public async Task<OrgUnitDto> UpdateUnitAsync(Guid id, SaveOrgUnitRequest req, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigOrg);
        await uow.ExecuteAsync(c => SaveUnitAsync(id, req, null, ifMatch, c), ct);
        return (await UnitsAsync(true, ct)).First(u => u.Id == id);
    }

    internal async Task<OrgUnit> SaveUnitAsync(Guid? id, SaveOrgUnitRequest req, string? source, IfMatch ifMatch, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var code = (req.Code ?? "").Trim().ToUpperInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(code, "^[A-Z0-9]{2,10}$")) errors["code"] = ["2–10 letters or digits"];
        Check.Names(req.NameEn, req.NameAr, errors);
        if (req.HeadUserId is { } headId && await users.GetAsync(headId, ct) is null) errors["headUserId"] = ["unknown_user"];
        Check.Throw(errors);

        var all = await db.OrgUnits.ToListAsync(ct);
        var unit = id is { } existing ? all.FirstOrDefault(u => u.Id == existing) ?? throw new NotFoundException() : null;
        if (unit is not null)
        {
            ifMatch.Check(unit.Version);
            if (unit.Code != code) throw new EpmsProblemException(422, "code_immutable");
        }
        else if (all.Any(u => u.Code == code)) throw new EpmsProblemException(409, "code_taken");
        if (req.ParentId is { } pid && all.All(u => u.Id != pid || !u.Active))
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["parentId"] = ["unknown_parent"] });

        var created = unit is null;
        unit ??= new OrgUnit { Id = Guid.CreateVersion7(), Code = code, CreatedAt = clock.UtcNow, Source = source ?? OrgSources.Manual };
        if (OrgTree.WouldCycle(unit.Id, req.ParentId, all.ToDictionary(u => u.Id, u => u.ParentId))) throw new EpmsProblemException(422, "cycle");
        var before = created ? null : Snapshot(unit, all);
        var renamed = unit.NameEn != req.NameEn.Trim() || unit.NameAr != req.NameAr.Trim();
        (unit.NameEn, unit.NameAr, unit.ParentId, unit.UpdatedAt) = (req.NameEn.Trim(), req.NameAr.Trim(), req.ParentId, clock.UtcNow);
        if (unit.HeadUserId != req.HeadUserId) (unit.HeadUserId, unit.HeadVacant) = (req.HeadUserId, false);
        if (req.Sort is { } sort) unit.Sort = sort;
        if (source is not null && !created) unit.Source = source;
        if (created) db.OrgUnits.Add(unit);
        else unit.Version++;
        var after = Snapshot(unit, all.Append(unit).DistinctBy(u => u.Id).ToList());
        if (!created && before == after) { unit.Version--; return unit; }

        audit.Record(created ? "adm.org_unit.created" : "adm.org_unit.updated", "adm.org_unit", unit.Id.ToString(), before, after);
        outbox.Publish(new OrgUnitChanged(unit.Id, unit.Code, created ? "created" : before!.ParentCode != after.ParentCode ? "moved" : "updated"));
        await history.RecordAsync(ConfigAreas.Org, $"unit:{unit.Code}", after,
            created ? $"Org unit {unit.NameEn} added" : $"Org unit {unit.NameEn} updated", created ? $"أُضيفت الإدارة {unit.NameAr}" : $"عُدّلت الإدارة {unit.NameAr}", ct);
        if (created || renamed) await userOrg.RefreshUnitAsync(new OrgUnitRef(unit.Id, unit.Code, unit.NameEn, unit.NameAr), ct);
        return unit;
    }

    public async Task<OrgUnitDto> SetUnitActiveAsync(Guid id, bool active, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigOrg);
        await uow.ExecuteAsync(async c =>
        {
            var all = await db.OrgUnits.ToListAsync(c);
            var unit = all.FirstOrDefault(u => u.Id == id) ?? throw new NotFoundException();
            ifMatch.Check(unit.Version);
            await SetUnitActiveCoreAsync(unit, all, active, c);
        }, ct);
        return (await UnitsAsync(true, ct)).First(u => u.Id == id);
    }

    internal async Task SetUnitActiveCoreAsync(OrgUnit unit, List<OrgUnit> all, bool active, CancellationToken ct)
    {
        if (unit.Active == active) return;
        if (!active && all.Any(u => u.ParentId == unit.Id && u.Active)) throw new EpmsProblemException(409, "has_active_children");
        var before = Snapshot(unit, all);
        (unit.Active, unit.UpdatedAt) = (active, clock.UtcNow);
        unit.Version++;
        var after = Snapshot(unit, all);
        audit.Record(active ? "adm.org_unit.activated" : "adm.org_unit.deactivated", "adm.org_unit", unit.Id.ToString(), before, after);
        outbox.Publish(new OrgUnitChanged(unit.Id, unit.Code, active ? "activated" : "deactivated"));
        await history.RecordAsync(ConfigAreas.Org, $"unit:{unit.Code}", after,
            active ? $"Org unit {unit.NameEn} reactivated" : $"Org unit {unit.NameEn} deactivated",
            active ? $"أُعيد تفعيل الإدارة {unit.NameAr}" : $"عُطّلت الإدارة {unit.NameAr}", ct);
    }

    public async Task DeleteUnitAsync(Guid id, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigOrg);
        await uow.ExecuteAsync(async c =>
        {
            var all = await db.OrgUnits.ToListAsync(c);
            var unit = all.FirstOrDefault(u => u.Id == id) ?? throw new NotFoundException();
            ifMatch.Check(unit.Version);
            await DeleteUnitCoreAsync(unit, all, c);
        }, ct);
    }

    private async Task DeleteUnitCoreAsync(OrgUnit unit, List<OrgUnit> all, CancellationToken ct)
    {
        var people = (await users.CountsAsync(ct)).ByOrgUnitCode.GetValueOrDefault(unit.Code);
        Check.NotInUse(("people", people), ("children", all.Count(u => u.ParentId == unit.Id)),
            ("documents", (await UsageAsync(ct)).DocumentsByOrgUnit.GetValueOrDefault(unit.Code)));
        var before = Snapshot(unit, all);
        db.OrgUnits.Remove(unit);
        audit.Record("adm.org_unit.deleted", "adm.org_unit", unit.Id.ToString(), before);
        outbox.Publish(new OrgUnitChanged(unit.Id, unit.Code, "deleted"));
        await history.RecordAsync(ConfigAreas.Org, $"unit:{unit.Code}", null, $"Org unit {unit.NameEn} deleted", $"حُذفت الإدارة {unit.NameAr}", ct);
    }

    // ── Locations and job titles ──

    public async Task<IReadOnlyList<LocationDto>> LocationsAsync(CancellationToken ct)
    {
        var admin = permissions.Has(AdmPermissions.ConfigOrg);
        var rows = await db.Locations.AsNoTracking().Where(l => admin || l.Active).OrderBy(l => l.NameEn).ToListAsync(ct);
        var counts = admin ? (await users.CountsAsync(ct)).ByLocation : new Dictionary<Guid, int>();
        return rows.Select(l => new LocationDto(l.Id, l.NameEn, l.NameAr, l.City, l.Country, l.TimeZone, counts.GetValueOrDefault(l.Id), l.Source, l.Active, l.Version)).ToList();
    }

    public async Task<LocationDto> SaveLocationAsync(Guid? id, SaveLocationRequest req, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigOrg);
        var row = await uow.ExecuteAsync(c => SaveLocationCoreAsync(id, req, OrgSources.Manual, ifMatch, c), ct);
        return (await LocationsAsync(ct)).First(l => l.Id == row.Id);
    }

    internal async Task<Location> SaveLocationCoreAsync(Guid? id, SaveLocationRequest req, string source, IfMatch ifMatch, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        Check.Names(req.NameEn, req.NameAr, errors);
        if (Check.Trim(req.TimeZone) is { } tz && !TimeZoneInfo.TryFindSystemTimeZoneById(tz, out _)) errors["timeZone"] = ["unknown_time_zone"];
        Check.Throw(errors);
        var row = id is { } existing ? await db.Locations.FirstOrDefaultAsync(l => l.Id == existing, ct) ?? throw new NotFoundException() : null;
        if (row is not null) ifMatch.Check(row.Version);
        var name = req.NameEn.Trim().ToLower();
        if (await db.Locations.AnyAsync(l => l.NameEn.ToLower() == name && (row == null || l.Id != row.Id), ct)) throw new EpmsProblemException(409, "name_taken");
        var created = row is null;
        row ??= new Location { Id = Guid.CreateVersion7(), CreatedAt = clock.UtcNow, Source = source };
        var before = created ? null : LocationSnapshot(row);
        (row.NameEn, row.NameAr, row.City, row.Country, row.TimeZone, row.UpdatedAt) =
            (req.NameEn.Trim(), req.NameAr.Trim(), Check.Trim(req.City), Check.Trim(req.Country), Check.Trim(req.TimeZone), clock.UtcNow);
        var after = LocationSnapshot(row);
        if (!created && before == after) return row;
        if (created) db.Locations.Add(row); else row.Version++;
        audit.Record(created ? "adm.location.created" : "adm.location.updated", "adm.location", row.Id.ToString(), before, after);
        await history.RecordAsync(ConfigAreas.Org, $"location:{row.Id}", after, created ? $"Location {row.NameEn} added" : $"Location {row.NameEn} updated",
            created ? $"أُضيف الموقع {row.NameAr}" : $"عُدّل الموقع {row.NameAr}", ct);
        return row;
    }

    public async Task DeleteLocationAsync(Guid id, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigOrg);
        await uow.ExecuteAsync(async c =>
        {
            var row = await db.Locations.FirstOrDefaultAsync(l => l.Id == id, c) ?? throw new NotFoundException();
            ifMatch.Check(row.Version);
            Check.NotInUse(("people", (await users.CountsAsync(c)).ByLocation.GetValueOrDefault(row.Id)));
            db.Locations.Remove(row);
            audit.Record("adm.location.deleted", "adm.location", row.Id.ToString(), LocationSnapshot(row));
            await history.RecordAsync(ConfigAreas.Org, $"location:{row.Id}", null, $"Location {row.NameEn} deleted", $"حُذف الموقع {row.NameAr}", c);
        }, ct);
    }

    public async Task<IReadOnlyList<JobTitleDto>> JobTitlesAsync(CancellationToken ct)
    {
        var admin = permissions.Has(AdmPermissions.ConfigOrg);
        var rows = await db.JobTitles.AsNoTracking().Where(t => admin || t.Active).OrderBy(t => t.NameEn).ToListAsync(ct);
        var counts = admin ? (await users.CountsAsync(ct)).ByJobTitleEn : new Dictionary<string, int>();
        return rows.Select(t => new JobTitleDto(t.Id, t.NameEn, t.NameAr, counts.GetValueOrDefault(t.NameEn), t.Source, t.Active, t.Version)).ToList();
    }

    public async Task<JobTitleDto> SaveJobTitleAsync(Guid? id, SaveJobTitleRequest req, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigOrg);
        var row = await uow.ExecuteAsync(c => SaveJobTitleCoreAsync(id, req, OrgSources.Manual, ifMatch, c), ct);
        return (await JobTitlesAsync(ct)).First(t => t.Id == row.Id);
    }

    internal async Task<JobTitle> SaveJobTitleCoreAsync(Guid? id, SaveJobTitleRequest req, string source, IfMatch ifMatch, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        Check.Names(req.NameEn, req.NameAr, errors);
        Check.Throw(errors);
        var row = id is { } existing ? await db.JobTitles.FirstOrDefaultAsync(t => t.Id == existing, ct) ?? throw new NotFoundException() : null;
        if (row is not null) ifMatch.Check(row.Version);
        var name = req.NameEn.Trim().ToLower();
        if (await db.JobTitles.AnyAsync(t => t.NameEn.ToLower() == name && (row == null || t.Id != row.Id), ct)) throw new EpmsProblemException(409, "name_taken");
        var created = row is null;
        row ??= new JobTitle { Id = Guid.CreateVersion7(), CreatedAt = clock.UtcNow, Source = source };
        var before = created ? null : TitleSnapshot(row);
        (row.NameEn, row.NameAr, row.UpdatedAt) = (req.NameEn.Trim(), req.NameAr.Trim(), clock.UtcNow);
        var after = TitleSnapshot(row);
        if (!created && before == after) return row;
        if (created) db.JobTitles.Add(row); else row.Version++;
        audit.Record(created ? "adm.job_title.created" : "adm.job_title.updated", "adm.job_title", row.Id.ToString(), before, after);
        await history.RecordAsync(ConfigAreas.Org, $"title:{row.Id}", after, created ? $"Job title {row.NameEn} added" : $"Job title {row.NameEn} updated",
            created ? $"أُضيف المسمى {row.NameAr}" : $"عُدّل المسمى {row.NameAr}", ct);
        return row;
    }

    public async Task DeleteJobTitleAsync(Guid id, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigOrg);
        await uow.ExecuteAsync(async c =>
        {
            var row = await db.JobTitles.FirstOrDefaultAsync(t => t.Id == id, c) ?? throw new NotFoundException();
            ifMatch.Check(row.Version);
            Check.NotInUse(("people", (await users.CountsAsync(c)).ByJobTitleEn.GetValueOrDefault(row.NameEn)));
            db.JobTitles.Remove(row);
            audit.Record("adm.job_title.deleted", "adm.job_title", row.Id.ToString(), TitleSnapshot(row));
            await history.RecordAsync(ConfigAreas.Org, $"title:{row.Id}", null, $"Job title {row.NameEn} deleted", $"حُذف المسمى {row.NameAr}", c);
        }, ct);
    }

    // ── Groups ──

    public async Task<IReadOnlyList<GroupDto>> GroupsAsync(CancellationToken ct)
    {
        var admin = permissions.Has(AdmPermissions.ConfigOrg);
        var rows = await db.Groups.AsNoTracking().Where(g => admin || g.Active).OrderBy(g => g.NameEn).ToListAsync(ct);
        var staticCounts = await db.GroupMembers.AsNoTracking().GroupBy(m => m.GroupId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var list = new List<GroupDto>();
        foreach (var g in rows)
        {
            var rule = ReadRule(g.Rule);
            var n = g.Kind == GroupKinds.Dynamic ? (admin ? (await users.MatchAsync(ToFilter(rule), ct)).Count : 0) : staticCounts.GetValueOrDefault(g.Id);
            list.Add(new GroupDto(g.Id, g.NameEn, g.NameAr, g.Kind, rule, n, g.Source, g.Active, g.Version));
        }
        return list;
    }

    public async Task<GroupDetailDto> GroupAsync(Guid id, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigOrg);
        var dto = (await GroupsAsync(ct)).FirstOrDefault(g => g.Id == id) ?? throw new NotFoundException();
        var ids = await MembersOfAsync(id, ct);
        var people = await users.GetManyAsync(ids, ct);
        return new GroupDetailDto(dto, people.OrderBy(p => p.NameEn).Select(Person).ToList());
    }

    internal async Task<IReadOnlyList<Guid>> MembersOfAsync(Guid groupId, CancellationToken ct)
    {
        var g = await db.Groups.AsNoTracking().FirstOrDefaultAsync(x => x.Id == groupId, ct) ?? throw new NotFoundException();
        return g.Kind == GroupKinds.Dynamic
            ? await users.MatchAsync(ToFilter(ReadRule(g.Rule)), ct)
            : await db.GroupMembers.AsNoTracking().Where(m => m.GroupId == groupId).Select(m => m.UserId).ToListAsync(ct);
    }

    public async Task<GroupDto> SaveGroupAsync(Guid? id, SaveGroupRequest req, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigOrg);
        var row = await uow.ExecuteAsync(c => SaveGroupCoreAsync(id, req, OrgSources.Manual, ifMatch, c), ct);
        return (await GroupsAsync(ct)).First(g => g.Id == row.Id);
    }

    internal async Task<Group> SaveGroupCoreAsync(Guid? id, SaveGroupRequest req, string source, IfMatch ifMatch, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        Check.Names(req.NameEn, req.NameAr, errors);
        if (req.Kind is not (GroupKinds.Static or GroupKinds.Dynamic)) errors["kind"] = ["static or dynamic"];
        if (req.Kind == GroupKinds.Dynamic)
        {
            var r = req.Rule;
            if (r is null || (r.OrgUnitCodes?.Count ?? 0) + (r.LocationIds?.Count ?? 0) + (r.JobTitles?.Count ?? 0) + (r.EmploymentTypes?.Count ?? 0) == 0)
                errors["rule"] = ["required"];
            else if (r.EmploymentTypes?.Any(e => !UserEmploymentTypes.All.Contains(e)) == true) errors["rule"] = ["unknown_employment_type"];
        }
        Check.Throw(errors);
        var row = id is { } existing ? await db.Groups.FirstOrDefaultAsync(g => g.Id == existing, ct) ?? throw new NotFoundException() : null;
        if (row is not null) ifMatch.Check(row.Version);
        var name = req.NameEn.Trim().ToLower();
        if (await db.Groups.AnyAsync(g => g.NameEn.ToLower() == name && (row == null || g.Id != row.Id), ct)) throw new EpmsProblemException(409, "name_taken");
        var created = row is null;
        row ??= new Group { Id = Guid.CreateVersion7(), CreatedAt = clock.UtcNow, Source = source };
        var before = created ? null : await GroupSnapshotAsync(row, ct);
        (row.NameEn, row.NameAr, row.Kind, row.UpdatedAt) = (req.NameEn.Trim(), req.NameAr.Trim(), req.Kind, clock.UtcNow);
        row.Rule = req.Kind == GroupKinds.Dynamic ? JsonSerializer.Serialize(req.Rule, ConfigHistory.Json) : null;
        if (created) db.Groups.Add(row); else row.Version++;
        if (req.Kind == GroupKinds.Dynamic && !created)
            db.GroupMembers.RemoveRange(await db.GroupMembers.Where(m => m.GroupId == row.Id).ToListAsync(ct));
        var after = await GroupSnapshotAsync(row, ct);
        if (!created && JsonSerializer.Serialize(before) == JsonSerializer.Serialize(after)) { row.Version--; return row; }
        audit.Record(created ? "adm.group.created" : "adm.group.updated", "adm.group", row.Id.ToString(), before, after);
        await history.RecordAsync(ConfigAreas.Org, $"group:{row.Id}", after, created ? $"Group {row.NameEn} added" : $"Group {row.NameEn} updated",
            created ? $"أُضيفت المجموعة {row.NameAr}" : $"عُدّلت المجموعة {row.NameAr}", ct);
        return row;
    }

    public async Task<GroupDetailDto> ChangeMembersAsync(Guid id, GroupMembersRequest req, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigOrg);
        await uow.ExecuteAsync(async c =>
        {
            var current = await db.GroupMembers.Where(m => m.GroupId == id).Select(m => m.UserId).ToListAsync(c);
            var target = current.Except(req.Remove ?? []).Union(req.Add ?? []).ToList();
            await SetMembersCoreAsync(id, target, c);
        }, ct);
        return await GroupAsync(id, ct);
    }

    internal async Task SetMembersCoreAsync(Guid groupId, IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var g = await db.Groups.FirstOrDefaultAsync(x => x.Id == groupId, ct) ?? throw new NotFoundException();
        if (g.Kind != GroupKinds.Static) throw new EpmsProblemException(422, "dynamic_group_members");
        var known = (await users.GetManyAsync(userIds, ct)).Select(u => u.Id).ToHashSet();
        var unknown = userIds.Where(u => !known.Contains(u)).ToList();
        if (unknown.Count > 0) throw new ValidationFailedException(new Dictionary<string, string[]> { ["members"] = [.. unknown.Select(u => u.ToString())] });
        var rows = await db.GroupMembers.Where(m => m.GroupId == groupId).ToListAsync(ct);
        var removed = rows.Where(r => !known.Contains(r.UserId)).ToList();
        var added = known.Where(u => rows.All(r => r.UserId != u)).ToList();
        if (removed.Count == 0 && added.Count == 0) return;
        db.GroupMembers.RemoveRange(removed);
        foreach (var u in added) db.GroupMembers.Add(new GroupMember { GroupId = groupId, UserId = u, AddedAt = clock.UtcNow, AddedBy = me.UserId });
        g.Version++;
        g.UpdatedAt = clock.UtcNow;
        audit.Record("adm.group.members_changed", "adm.group", groupId.ToString(), new { removed = removed.Select(r => r.UserId) }, new { added });
        outbox.Publish(new OrgMembershipChanged("group", groupId, added, removed.Select(r => r.UserId).ToList()));
        var snapshot = new GroupSnapshot(g.NameEn, g.NameAr, g.Kind, null, rows.Select(r => r.UserId).Except(removed.Select(r => r.UserId)).Union(added).OrderBy(x => x).ToList(), g.Active);
        await history.RecordAsync(ConfigAreas.Org, $"group:{groupId}", snapshot, $"Group {g.NameEn} members changed", $"تغيّر أعضاء المجموعة {g.NameAr}", ct);
    }

    public async Task DeleteGroupAsync(Guid id, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigOrg);
        await uow.ExecuteAsync(async c =>
        {
            var row = await db.Groups.FirstOrDefaultAsync(g => g.Id == id, c) ?? throw new NotFoundException();
            ifMatch.Check(row.Version);
            var before = await GroupSnapshotAsync(row, c);
            db.Groups.Remove(row); // members cascade
            audit.Record("adm.group.deleted", "adm.group", row.Id.ToString(), before);
            outbox.Publish(new OrgMembershipChanged("group", row.Id, [], before.Members));
            await history.RecordAsync(ConfigAreas.Org, $"group:{row.Id}", null, $"Group {row.NameEn} deleted", $"حُذفت المجموعة {row.NameAr}", c);
        }, ct);
    }

    // ── Rollback ──

    public async Task RestoreAsync(string area, string objectKey, string? snapshot, CancellationToken ct)
    {
        var (kind, key) = (objectKey.Split(':', 2)[0], objectKey.Split(':', 2).ElementAtOrDefault(1) ?? "");
        switch (kind)
        {
            case "unit":
            {
                var all = await db.OrgUnits.ToListAsync(ct);
                var unit = all.FirstOrDefault(u => u.Code == key);
                if (Snap.Read<UnitSnapshot>(snapshot) is not { } s)
                {
                    if (unit is not null) await DeleteUnitCoreAsync(unit, all, ct);
                    return;
                }
                var parent = s.ParentCode is null ? null : all.FirstOrDefault(u => u.Code == s.ParentCode)
                    ?? throw new EpmsProblemException(409, "rollback_conflict", new Dictionary<string, string[]> { ["parentCode"] = [s.ParentCode] });
                var target = unit ?? new OrgUnit { Id = Guid.CreateVersion7(), Code = s.Code, CreatedAt = clock.UtcNow };
                if (OrgTree.WouldCycle(target.Id, parent?.Id, all.ToDictionary(u => u.Id, u => u.ParentId))) throw new EpmsProblemException(409, "cycle");
                (target.NameEn, target.NameAr, target.ParentId, target.HeadUserId, target.Active, target.Sort, target.UpdatedAt) =
                    (s.NameEn, s.NameAr, parent?.Id, s.HeadUserId, s.Active, s.Sort, clock.UtcNow);
                if (unit is null) db.OrgUnits.Add(target); else target.Version++;
                audit.Record("adm.org_unit.restored", "adm.org_unit", target.Id.ToString(), unit is null ? null : Snapshot(unit, all), s);
                outbox.Publish(new OrgUnitChanged(target.Id, target.Code, "restored"));
                await userOrg.RefreshUnitAsync(new OrgUnitRef(target.Id, target.Code, target.NameEn, target.NameAr), ct);
                return;
            }
            case "location":
            {
                var id = Guid.Parse(key);
                var row = await db.Locations.FirstOrDefaultAsync(l => l.Id == id, ct);
                if (Snap.Read<NamedSnapshot>(snapshot) is not { } s)
                {
                    if (row is null) return;
                    Check.NotInUse(("people", (await users.CountsAsync(ct)).ByLocation.GetValueOrDefault(row.Id)));
                    db.Locations.Remove(row);
                    return;
                }
                var target = row ?? new Location { Id = id, CreatedAt = clock.UtcNow };
                (target.NameEn, target.NameAr, target.City, target.Country, target.TimeZone, target.Active, target.UpdatedAt) =
                    (s.NameEn, s.NameAr, s.City, s.Country, s.TimeZone, s.Active, clock.UtcNow);
                if (row is null) db.Locations.Add(target); else target.Version++;
                audit.Record("adm.location.restored", "adm.location", id.ToString(), null, s);
                return;
            }
            case "title":
            {
                var id = Guid.Parse(key);
                var row = await db.JobTitles.FirstOrDefaultAsync(t => t.Id == id, ct);
                if (Snap.Read<NamedSnapshot>(snapshot) is not { } s)
                {
                    if (row is null) return;
                    Check.NotInUse(("people", (await users.CountsAsync(ct)).ByJobTitleEn.GetValueOrDefault(row.NameEn)));
                    db.JobTitles.Remove(row);
                    return;
                }
                var target = row ?? new JobTitle { Id = id, CreatedAt = clock.UtcNow };
                (target.NameEn, target.NameAr, target.Active, target.UpdatedAt) = (s.NameEn, s.NameAr, s.Active, clock.UtcNow);
                if (row is null) db.JobTitles.Add(target); else target.Version++;
                audit.Record("adm.job_title.restored", "adm.job_title", id.ToString(), null, s);
                return;
            }
            case "group":
            {
                var id = Guid.Parse(key);
                var row = await db.Groups.FirstOrDefaultAsync(g => g.Id == id, ct);
                if (Snap.Read<GroupSnapshot>(snapshot) is not { } s)
                {
                    if (row is not null) db.Groups.Remove(row);
                    return;
                }
                var target = row ?? new Group { Id = id, CreatedAt = clock.UtcNow };
                (target.NameEn, target.NameAr, target.Kind, target.Active, target.UpdatedAt) = (s.NameEn, s.NameAr, s.Kind, s.Active, clock.UtcNow);
                target.Rule = s.Rule is null ? null : JsonSerializer.Serialize(s.Rule, ConfigHistory.Json);
                if (row is null) db.Groups.Add(target); else target.Version++;
                var members = await db.GroupMembers.Where(m => m.GroupId == id).ToListAsync(ct);
                db.GroupMembers.RemoveRange(members.Where(m => !s.Members.Contains(m.UserId)));
                var known = (await users.GetManyAsync(s.Members, ct)).Select(u => u.Id);
                foreach (var u in known.Where(u => members.All(m => m.UserId != u)))
                    db.GroupMembers.Add(new GroupMember { GroupId = id, UserId = u, AddedAt = clock.UtcNow, AddedBy = me.UserId });
                audit.Record("adm.group.restored", "adm.group", id.ToString(), null, s);
                outbox.Publish(new OrgMembershipChanged("group", id, [], []));
                return;
            }
            default:
                throw new EpmsProblemException(409, "rollback_not_supported");
        }
    }

    // ── Helpers ──

    private async Task<ConfigUsage> UsageAsync(CancellationToken ct) =>
        usage.FirstOrDefault() is { } u ? await u.CountAsync(ct) : ConfigUsage.None;

    internal static UnitSnapshot Snapshot(OrgUnit u, IReadOnlyList<OrgUnit> all) =>
        new(u.Code, u.NameEn, u.NameAr, u.ParentId is { } p ? all.FirstOrDefault(x => x.Id == p)?.Code : null, u.HeadUserId, u.Active, u.Sort);

    private static NamedSnapshot LocationSnapshot(Location l) => new(l.NameEn, l.NameAr, l.City, l.Country, l.TimeZone, l.Active);
    private static NamedSnapshot TitleSnapshot(JobTitle t) => new(t.NameEn, t.NameAr, null, null, null, t.Active);

    private async Task<GroupSnapshot> GroupSnapshotAsync(Group g, CancellationToken ct) => new(g.NameEn, g.NameAr, g.Kind, ReadRule(g.Rule),
        g.Kind == GroupKinds.Static ? await db.GroupMembers.Where(m => m.GroupId == g.Id).Select(m => m.UserId).OrderBy(x => x).ToListAsync(ct) : [], g.Active);

    internal static GroupRule? ReadRule(string? json) => json is null ? null : JsonSerializer.Deserialize<GroupRule>(json, ConfigHistory.Json);

    internal static UserFilter ToFilter(GroupRule? r) => new(r?.OrgUnitCodes, r?.LocationIds, r?.JobTitles, r?.EmploymentTypes);

    private static OrgUnitDto ToDto(OrgUnit u, IReadOnlyList<OrgUnit> all, UserSummary? head, int people) =>
        new(u.Id, u.Code, u.NameEn, u.NameAr, u.ParentId, u.ParentId is { } p ? all.FirstOrDefault(x => x.Id == p)?.Code : null,
            head is null ? null : u.HeadUserId, head?.NameEn, head?.NameAr, u.HeadVacant, people, u.Source, u.Active, u.Sort, u.Version);

    internal static OrgPersonDto Person(UserSummary s) => new(s.Id, s.NameEn, s.NameAr, s.Initials, s.AvatarColor, s.JobTitleEn, s.JobTitleAr);
}
