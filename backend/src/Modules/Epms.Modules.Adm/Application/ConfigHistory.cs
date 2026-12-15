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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Adm.Application;

public sealed record ConfigVersionDto(Guid Id, string Area, string ObjectKey, int VersionNo, string SummaryEn, string SummaryAr, string? ChangedBy,
    string? ChangedByName, DateTimeOffset ChangedAt, bool Restorable, Guid? RollbackOf, bool HasPrevious);
public sealed record DiffLineDto(string Op, string Text);
public sealed record ConfigDiffDto(ConfigVersionDto Version, ConfigVersionDto? Against, IReadOnlyList<DiffLineDto> Lines);
public sealed record RollbackPreviewDto(ConfigVersionDto Version, ConfigVersionDto Target, IReadOnlyList<DiffLineDto> Lines);

/// <summary>Restores one area's object from a snapshot during a rollback. Must not record its own config version.</summary>
public interface IConfigRestorer
{
    IReadOnlyList<string> Areas { get; }
    /// <summary>Applies <paramref name="snapshot"/> (null = the object should not exist). Throws 409 when that would break a rule.</summary>
    Task RestoreAsync(string area, string objectKey, string? snapshot, CancellationToken ct);
}

/// <summary>
/// ADM-10: every configuration write records a snapshot in the same transaction as the change and its audit event. Rollback
/// creates a new version equal to the chosen old one; history is never changed. Restorers are resolved when a rollback runs
/// (they depend on this class, so they can't be constructor dependencies).
/// </summary>
public sealed class ConfigHistory(AdmDbContext db, ICurrentUser me, IClock clock, IOutbox outbox, IAuditWriter audit, IPermissionService permissions,
    IUnitOfWork uow, IServiceProvider services) : IConfigHistoryRecorder
{
    Task IConfigHistoryRecorder.RecordAsync(string area, string objectKey, object snapshot, string summaryEn, string summaryAr, CancellationToken ct) =>
        ConfigAreas.All.Contains(area) ? RecordExternalAsync(area, objectKey, snapshot, summaryEn, summaryAr, ct)
            : throw new ArgumentOutOfRangeException(nameof(area), area, "Unknown configuration area");

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Records a version of one object. Call inside the unit of work that makes the change.</summary>
    public async Task<ConfigVersion> RecordAsync(string area, string objectKey, object? snapshot, string summaryEn, string summaryAr, CancellationToken ct,
        Guid? rollbackOf = null, bool restorable = true)
    {
        var last = await db.ConfigVersions.Where(v => v.Area == area && v.ObjectKey == objectKey).MaxAsync(v => (int?)v.VersionNo, ct) ?? 0;
        var pending = db.ConfigVersions.Local.Where(v => v.Area == area && v.ObjectKey == objectKey).Select(v => v.VersionNo).DefaultIfEmpty(0).Max();
        var row = new ConfigVersion
        {
            Id = Guid.CreateVersion7(), Area = area, ObjectKey = objectKey, VersionNo = Math.Max(last, pending) + 1,
            Snapshot = snapshot switch { null => null, string s => s, _ => JsonSerializer.Serialize(snapshot, Json) },
            Restorable = restorable, ChangedBy = me.UserId, ChangedByName = me.DisplayName ?? me.UserId, ChangedAt = clock.UtcNow,
            SummaryEn = summaryEn, SummaryAr = summaryAr, RollbackOf = rollbackOf,
        };
        db.ConfigVersions.Add(row);
        outbox.Publish(new ConfigVersionCreated(row.Id, area, objectKey, row.VersionNo, rollbackOf));
        return row;
    }

    public IReadOnlyList<string> VisibleAreas()
    {
        if (permissions.Has(AdmPermissions.ConfigOrg)) return ConfigAreas.All;
        if (permissions.Has(AdmPermissions.ConfigDocuments)) return ConfigAreas.DocumentSetup;
        permissions.Require(AdmPermissions.ConfigOrg);
        return [];
    }

    private void RequireArea(string area)
    {
        if (!VisibleAreas().Contains(area)) throw new ForbiddenException();
    }

    public async Task<Page<ConfigVersionDto>> ListAsync(string? area, DateTimeOffset? from, DateTimeOffset? to, string? cursor, int? limit, CancellationToken ct)
    {
        var areas = VisibleAreas();
        if (area is not null && !areas.Contains(area)) throw new ForbiddenException();
        var q = db.ConfigVersions.AsNoTracking().Where(v => areas.Contains(v.Area));
        if (area is not null) q = q.Where(v => v.Area == area);
        if (from is { } f) q = q.Where(v => v.ChangedAt >= f);
        if (to is { } t) q = q.Where(v => v.ChangedAt < t);
        if (Cursor.Decode<CursorKey>(cursor) is { } c) q = q.Where(v => v.ChangedAt < c.At || v.ChangedAt == c.At && v.Id.CompareTo(c.Id) < 0);
        var take = Cursor.Limit(limit);
        var rows = await q.OrderByDescending(v => v.ChangedAt).ThenByDescending(v => v.Id).Take(take + 1).ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var previous = PreviousExists(page);
        return new Page<ConfigVersionDto>(page.Select(v => ToDto(v, previous.Contains(v.Id))).ToList(),
            rows.Count > take ? Cursor.Encode(new CursorKey(page[^1].ChangedAt, page[^1].Id)) : null);
    }

    private sealed record CursorKey(DateTimeOffset At, Guid Id);

    public async Task<ConfigVersionDto> GetAsync(Guid id, CancellationToken ct)
    {
        var v = await LoadAsync(id, ct);
        return ToDto(v, v.VersionNo > 1);
    }

    /// <summary>Diff of a version against another version of the same object (default: the one before it).</summary>
    public async Task<ConfigDiffDto> DiffAsync(Guid id, Guid? against, CancellationToken ct)
    {
        var v = await LoadAsync(id, ct);
        var other = against is { } a ? await LoadAsync(a, ct) : await PreviousAsync(v, ct);
        if (other is not null && (other.Area != v.Area || other.ObjectKey != v.ObjectKey)) throw new EpmsProblemException(422, "different_object");
        var (older, newer) = other is not null && other.VersionNo > v.VersionNo ? (v, other) : (other, v);
        var lines = YamlDiff.Diff(older is null ? [] : YamlDiff.ToLines(older.Snapshot), YamlDiff.ToLines(newer!.Snapshot));
        return new ConfigDiffDto(ToDto(v, other is not null), other is null ? null : ToDto(other, true), lines.Select(l => new DiffLineDto(l.Op.ToString(), l.Text)).ToList());
    }

    /// <summary>What a rollback of this version would change now (the confirm modal lists it).</summary>
    public async Task<RollbackPreviewDto> PreviewRollbackAsync(Guid id, CancellationToken ct)
    {
        var (v, target) = await RollbackTargetAsync(id, ct);
        var current = await LatestAsync(v.Area, v.ObjectKey, ct);
        var lines = YamlDiff.Diff(YamlDiff.ToLines(current.Snapshot), YamlDiff.ToLines(target.Snapshot));
        return new RollbackPreviewDto(ToDto(v, true), ToDto(target, false), lines.Select(l => new DiffLineDto(l.Op.ToString(), l.Text)).ToList());
    }

    /// <summary>Rolls back "vN": restores the snapshot of v(N−1) as a new version. Refused (409) when that would break a rule.</summary>
    public async Task<ConfigVersionDto> RollbackAsync(Guid id, CancellationToken ct)
    {
        var (v, target) = await RollbackTargetAsync(id, ct);
        var restorer = services.GetServices<IConfigRestorer>().FirstOrDefault(r => r.Areas.Contains(v.Area)) ?? throw new EpmsProblemException(409, "rollback_not_supported");
        var created = await uow.ExecuteAsync(async c =>
        {
            await restorer.RestoreAsync(v.Area, v.ObjectKey, target.Snapshot, c);
            var row = await RecordAsync(v.Area, v.ObjectKey, target.Snapshot,
                $"Rolled back to v{target.VersionNo}: {RootSummary(target.SummaryEn)}", $"استرجاع الإصدار {target.VersionNo}: {RootSummary(target.SummaryAr)}", c, rollbackOf: v.Id);
            audit.Record("adm.config.rolled_back", "adm.config_version", row.Id.ToString(),
                new { v.Area, v.ObjectKey, from = v.VersionNo }, new { v.Area, v.ObjectKey, restored = target.VersionNo, created = row.VersionNo });
            return row;
        }, ct);
        return ToDto(created, true);
    }

    private async Task<(ConfigVersion Version, ConfigVersion Target)> RollbackTargetAsync(Guid id, CancellationToken ct)
    {
        var v = await LoadAsync(id, ct);
        if (!v.Restorable) throw new EpmsProblemException(409, "rollback_not_supported");
        var target = await PreviousAsync(v, ct) ?? throw new EpmsProblemException(409, "no_previous_version");
        if (!target.Restorable) throw new EpmsProblemException(409, "rollback_not_supported");
        return (v, target);
    }

    private async Task<ConfigVersion> LoadAsync(Guid id, CancellationToken ct)
    {
        var v = await db.ConfigVersions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException();
        RequireArea(v.Area);
        return v;
    }

    private Task<ConfigVersion?> PreviousAsync(ConfigVersion v, CancellationToken ct) =>
        db.ConfigVersions.AsNoTracking().Where(x => x.Area == v.Area && x.ObjectKey == v.ObjectKey && x.VersionNo < v.VersionNo)
            .OrderByDescending(x => x.VersionNo).FirstOrDefaultAsync(ct);

    private async Task<ConfigVersion> LatestAsync(string area, string key, CancellationToken ct) =>
        await db.ConfigVersions.AsNoTracking().Where(x => x.Area == area && x.ObjectKey == key).OrderByDescending(x => x.VersionNo).FirstAsync(ct);

    /// <summary>Version numbers are contiguous per object, so every version after the first has a previous one.</summary>
    private static HashSet<Guid> PreviousExists(IReadOnlyList<ConfigVersion> rows) => rows.Where(r => r.VersionNo > 1).Select(r => r.Id).ToHashSet();

    private static ConfigVersionDto ToDto(ConfigVersion v, bool hasPrevious) => new(v.Id, v.Area, v.ObjectKey, v.VersionNo, v.SummaryEn, v.SummaryAr,
        v.ChangedBy, v.ChangedByName, v.ChangedAt, v.Restorable, v.RollbackOf, hasPrevious);

    /// <summary>Snapshots another module's configuration change (security from M01, workflow from M08, AI from M22). Not restorable here.</summary>
    internal Task RecordExternalAsync(string area, string objectKey, object snapshot, string summaryEn, string summaryAr, CancellationToken ct) =>
        uow.ExecuteAsync(c => RecordAsync(area, objectKey, snapshot, summaryEn, summaryAr, c, restorable: false), ct);

    /// <summary>A rollback of a rollback names the original change once, not "Rolled back to v5: Rolled back to v3: …".</summary>
    internal static string RootSummary(string summary) =>
        System.Text.RegularExpressions.Regex.Replace(summary, @"^(?:(?:Rolled back to v\d+|استرجاع الإصدار \d+): )+", "");
}
