using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Time;
using Epms.Modules.Cmp.Contracts;
using Epms.Modules.Cmp.Domain;
using Epms.Modules.Cmp.Infrastructure;
using Epms.Modules.Lib.Application;
using Epms.Modules.Lib.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Cmp.Application;

public sealed record FrameworkRequest(string? Short, string? NameEn, string? NameAr, string? AuthorityEn, string? AuthorityAr, string? Version, string? Kind,
    string? Color);
public sealed record DomainRequest(string? Code, string? NameEn, string? NameAr);
public sealed record ControlRequest(string? Code, Guid? DomainId, string? TitleEn, string? TitleAr, string? TextEn, string? TextAr);

public sealed record ControlRow(Guid Id, string Code, string? TitleEn, string? TitleAr, Guid DomainId, string Status, string Coverage, bool ViaEquivalence,
    bool Pending, IReadOnlyList<string> Documents);
public sealed record FrameworkDetail(FrameworkInfo Framework, string? PredecessorVersion, DateTimeOffset? ImportedAt, bool CanManage, bool CanMap);
public sealed record ChangeRow(Guid Id, string Change, string Code, string? TitleEn, string? TitleAr, IReadOnlyDictionary<string, object?[]>? Diff,
    IReadOnlyList<DocRef> Impacted);
public sealed record DocRef(Guid Id, string Code, string? TitleEn, string? TitleAr);
public sealed record ChangeLogDto(string? FromVersion, string ToVersion, DateTimeOffset? ImportedAt, IReadOnlyList<ChangeRow> Items);
public sealed record FrameworkListDto(IReadOnlyList<FrameworkInfo> Items, bool CanManage);

/// <summary>Frameworks, domains and controls (CMP-01, CMP-03) and the read side shared with other modules.</summary>
internal sealed class FrameworkService(CmpDbContext db, CmpAccess access, CoverageService coverage, IUnitOfWork uow, IAuditWriter audit, IOutbox outbox,
    IClock clock, IDocumentCatalogue docs, TagSync tags) : IFrameworkQuery, IControlQuery, IFrameworkDirectory
{
    // ── read ────────────────────────────────────────────────────────────────────────────────────────────────────

    internal static FrameworkInfo Info(Framework f, CoverageModel m)
    {
        var cov = m.ByFramework.TryGetValue(f.Id, out var c) ? c : new FrameworkCoverage(f.Id, 0, 0, 0, 0, []);
        var domains = m.Domains.Where(d => d.FrameworkId == f.Id).Select(d =>
        {
            var dc = cov.Domains.FirstOrDefault(x => x.DomainId == d.Id);
            return new DomainInfo(d.Id, d.Code, d.NameEn, d.NameAr, d.Sort, dc?.Controls ?? 0, dc?.Mapped ?? 0);
        }).ToList();
        return new FrameworkInfo(f.Id, f.Key, f.Short, f.NameEn, f.NameAr, f.AuthorityEn, f.AuthorityAr, f.Version, f.Kind, f.Color, f.Active, f.PredecessorId,
            cov.Controls, cov.Mapped, cov.Full, cov.Partial, cov.Pct, domains);
    }

    internal static ControlInfo ControlInfoOf(Control c, CoverageModel m)
    {
        var lvl = m.Level(c.Id);
        var fw = m.Frameworks.First(f => f.Id == c.FrameworkId);
        return new ControlInfo(c.Id, c.FrameworkId, fw.Short, c.DomainId, c.Code, c.TitleEn, c.TitleAr, c.TextEn, c.TextAr, c.Status, lvl.Level, lvl.ViaEquivalence);
    }

    public async Task<FrameworkListDto> ListForUserAsync(CancellationToken ct)
    {
        access.RequireRead();
        return new FrameworkListDto(await ListAsync(false, ct), access.CanManageFrameworks);
    }

    public async Task<IReadOnlyList<FrameworkInfo>> ListAsync(bool activeOnly, CancellationToken ct)
    {
        var m = await coverage.ModelAsync(ct);
        return m.Frameworks.Where(f => !activeOnly || f.Active).Select(f => Info(f, m)).ToList();
    }

    public async Task<FrameworkInfo?> GetAsync(Guid id, CancellationToken ct)
    {
        var m = await coverage.ModelAsync(ct);
        return m.Frameworks.FirstOrDefault(f => f.Id == id) is { } f ? Info(f, m) : null;
    }

    public async Task<FrameworkDetail> DetailAsync(Guid id, CancellationToken ct)
    {
        access.RequireRead();
        var m = await coverage.ModelAsync(ct);
        var f = m.Frameworks.FirstOrDefault(x => x.Id == id);
        if (f is null)
        {
            // An old version: send the client to the current one (the page links by id).
            var old = await db.Frameworks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("framework_not_found");
            var cur = old;
            while (cur.SupersededById is { } next) cur = await db.Frameworks.AsNoTracking().FirstAsync(x => x.Id == next, ct);
            f = m.Frameworks.First(x => x.Id == cur.Id);
        }
        var pred = f.PredecessorId is { } p ? await db.Frameworks.AsNoTracking().Where(x => x.Id == p).Select(x => x.Version).FirstOrDefaultAsync(ct) : null;
        return new FrameworkDetail(Info(f, m), pred, f.PredecessorId is null ? null : f.CreatedAt, access.CanManageFrameworks, access.CanMapAny);
    }

    public async Task<IReadOnlyList<ControlInfo>> ControlsAsync(Guid frameworkId, CancellationToken ct)
    {
        var m = await coverage.ModelAsync(ct);
        return m.Controls.Where(c => c.FrameworkId == frameworkId).Select(c => ControlInfoOf(c, m)).ToList();
    }

    public async Task<IReadOnlyList<ControlRow>> ControlRowsAsync(Guid frameworkId, string? q, Guid? domain, string? coverageFilter, CancellationToken ct)
    {
        access.RequireRead();
        var m = await coverage.ModelAsync(ct);
        if (m.Frameworks.All(f => f.Id != frameworkId)) throw new NotFoundException("framework_not_found");
        var list = m.Controls.Where(c => c.FrameworkId == frameworkId && c.Status == ControlStatuses.Active);
        if (domain is { } d) list = list.Where(c => c.DomainId == d);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var t = q.Trim();
            list = list.Where(c => c.Code.Contains(t, StringComparison.OrdinalIgnoreCase) || (c.TitleEn?.Contains(t, StringComparison.OrdinalIgnoreCase) ?? false)
                || (c.TitleAr?.Contains(t, StringComparison.Ordinal) ?? false));
        }
        if (coverageFilter is CoverageLevels.Full or CoverageLevels.Partial or CoverageLevels.None)
            list = list.Where(c => m.Level(c.Id).Level == coverageFilter);
        var rows = list.ToList();
        var docIds = rows.SelectMany(c => m.DocumentsByControl.GetValueOrDefault(c.Id) ?? []).Distinct().ToList();
        var codes = (await docs.GetManyAsync(docIds, ct)).ToDictionary(x => x.Id, x => x.Code);
        return rows.Select(c =>
        {
            var lvl = m.Level(c.Id);
            var dcs = (m.DocumentsByControl.GetValueOrDefault(c.Id) ?? []).Select(id => codes.GetValueOrDefault(id)).OfType<string>().Order().ToList();
            return new ControlRow(c.Id, c.Code, c.TitleEn, c.TitleAr, c.DomainId, c.Status, lvl.Level, lvl.ViaEquivalence, lvl.Pending, dcs);
        }).ToList();
    }

    public async Task<ChangeLogDto> ChangesAsync(Guid frameworkId, CancellationToken ct)
    {
        access.RequireRead();
        var f = await db.Frameworks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == frameworkId, ct) ?? throw new NotFoundException("framework_not_found");
        var from = f.PredecessorId is { } p ? await db.Frameworks.AsNoTracking().Where(x => x.Id == p).Select(x => x.Version).FirstOrDefaultAsync(ct) : null;
        var changes = await db.Changes.AsNoTracking().Where(c => c.FrameworkId == frameworkId).ToListAsync(ct);
        var order = new Dictionary<string, int> { ["added"] = 0, ["changed"] = 1, ["removed"] = 2 };
        var docIds = changes.SelectMany(c => c.ImpactedDocumentIds).Distinct().ToList();
        var docMap = (await docs.GetManyAsync(docIds, ct)).ToDictionary(d => d.Id);
        var items = changes.OrderBy(c => order[c.Change]).ThenBy(c => c.ControlCode).Select(c => new ChangeRow(c.Id, c.Change, c.ControlCode, c.TitleEn, c.TitleAr,
            System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object?[]>>(c.Diff),
            c.ImpactedDocumentIds.Where(docMap.ContainsKey).Select(id => docMap[id]).Select(d => new DocRef(d.Id, d.Code, d.TitleEn, d.TitleAr)).ToList())).ToList();
        return new ChangeLogDto(from, f.Version, f.PredecessorId is null ? null : f.CreatedAt, items);
    }

    public async Task<ControlInfo?> GetByCodeAsync(string code, CancellationToken ct)
    {
        var m = await coverage.ModelAsync(ct);
        var c = m.Controls.Where(x => string.Equals(x.Code, code, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => m.Frameworks.First(f => f.Id == x.FrameworkId).Active).FirstOrDefault();
        return c is null ? null : ControlInfoOf(c, m);
    }

    async Task<ControlInfo?> IControlQuery.GetAsync(Guid id, CancellationToken ct)
    {
        var m = await coverage.ModelAsync(ct);
        return m.Controls.FirstOrDefault(c => c.Id == id) is { } c ? ControlInfoOf(c, m) : null;
    }

    async Task<IReadOnlyList<FrameworkRef>> IFrameworkDirectory.ListAsync(CancellationToken ct)
    {
        var firstAdded = await db.Frameworks.AsNoTracking().GroupBy(f => f.Key).Select(g => new { g.Key, At = g.Min(f => f.CreatedAt) }).ToDictionaryAsync(x => x.Key, x => x.At, ct);
        return (await db.Frameworks.AsNoTracking().Where(f => f.SupersededById == null).ToListAsync(ct)).OrderBy(f => firstAdded[f.Key])
            .Select(f => new FrameworkRef(f.Key, f.Short, f.NameEn ?? f.NameAr ?? f.Short, f.NameAr ?? f.NameEn ?? f.Short)).ToList();
    }

    // ── write ───────────────────────────────────────────────────────────────────────────────────────────────────

    public Task<FrameworkInfo> CreateAsync(FrameworkRequest r, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            access.RequireManage();
            var errors = new Dictionary<string, string[]>();
            var nameEn = Texts.Clean(r.NameEn, 200); var nameAr = Texts.Clean(r.NameAr, 200);
            var version = Texts.Clean(r.Version, 20);
            var authority = Texts.Clean(r.AuthorityEn, 200) ?? Texts.Clean(r.AuthorityAr, 200);
            if (nameEn is null && nameAr is null) errors["nameEn"] = ["required"];
            if (version is null) errors["version"] = ["required"];
            if (authority is null) errors["authorityEn"] = ["required"];
            if (r.Kind is not null && !FrameworkKinds.Valid(r.Kind)) errors["kind"] = ["invalid"];
            if (r.Color is not null && !FrameworkColors.Valid(r.Color)) errors["color"] = ["invalid"];
            if (errors.Count > 0) throw new ValidationFailedException(errors);
            var given = Texts.Clean(r.Short, 20);
            var shortCode = given ?? Abbreviate(nameEn ?? nameAr!);
            if (given is null)
            {
                // Derived from the name: two frameworks with similar names get CF, CF2, CF3… rather than a conflict the user can't fix from the modal.
                var taken = await db.Frameworks.Where(f => f.Short.StartsWith(shortCode)).Select(f => f.Short).ToListAsync(c);
                for (var n = 2; taken.Contains(shortCode, StringComparer.OrdinalIgnoreCase); n++) shortCode = $"{Abbreviate(nameEn ?? nameAr!)}{n}";
            }
            else if (await db.Frameworks.AnyAsync(f => f.Short == shortCode && f.Version == version, c)) throw new ConflictException("framework_exists");
            var count = await db.Frameworks.CountAsync(f => f.SupersededById == null, c);
            var f = new Framework
            {
                Id = Guid.CreateVersion7(), Short = shortCode, NameEn = nameEn, NameAr = nameAr, AuthorityEn = Texts.Clean(r.AuthorityEn, 200),
                AuthorityAr = Texts.Clean(r.AuthorityAr, 200), Version = version!, Kind = r.Kind ?? FrameworkKinds.Regulatory,
                Color = r.Color ?? FrameworkColors.Palette[count % FrameworkColors.Palette.Length], Active = true, LastPct = 0, CreatedBy = access.Me,
                CreatedAt = clock.UtcNow,
            };
            f.Key = f.Id.ToString("N")[..12];
            db.Frameworks.Add(f);
            await db.SaveChangesAsync(c);
            audit.Record("framework.created", "framework", f.Id.ToString(), null, new { f.Short, f.Version, f.Kind });
            outbox.Publish(new FrameworkCreated(f.Id, f.Short, f.Version, f.Kind));
            coverage.Forget();
            return (await GetAsync(f.Id, c))!;
        }, ct);

    /// <summary>Short code from the name's initials ("Cloud Security Controls" → "CSC"), letters and digits only.</summary>
    internal static string Abbreviate(string name)
    {
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).ToList();
        var s = words.Count > 1 ? string.Concat(words.Select(w => char.ToUpperInvariant(w[0]))) : new string(name.Where(char.IsLetterOrDigit).Take(6).ToArray()).ToUpperInvariant();
        return s.Length == 0 ? "FW" : s[..Math.Min(s.Length, 12)];
    }

    public Task<FrameworkInfo> PatchAsync(Guid id, FrameworkRequest r, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            access.RequireManage();
            var f = await db.Frameworks.FirstOrDefaultAsync(x => x.Id == id && x.SupersededById == null, c) ?? throw new NotFoundException("framework_not_found");
            var before = new { f.Short, f.NameEn, f.NameAr, f.AuthorityEn, f.AuthorityAr, f.Version, f.Kind, f.Color };
            if (r.NameEn is not null) f.NameEn = Texts.Clean(r.NameEn, 200);
            if (r.NameAr is not null) f.NameAr = Texts.Clean(r.NameAr, 200);
            if (f.NameEn is null && f.NameAr is null) throw new ValidationFailedException(new Dictionary<string, string[]> { ["nameEn"] = ["required"] });
            if (r.AuthorityEn is not null) f.AuthorityEn = Texts.Clean(r.AuthorityEn, 200);
            if (r.AuthorityAr is not null) f.AuthorityAr = Texts.Clean(r.AuthorityAr, 200);
            if (r.Version is not null) f.Version = Texts.Clean(r.Version, 20) ?? f.Version;
            if (r.Short is not null) f.Short = Texts.Clean(r.Short, 20) ?? f.Short;
            if (r.Kind is not null) f.Kind = FrameworkKinds.Valid(r.Kind) ? r.Kind : throw new ValidationFailedException(new Dictionary<string, string[]> { ["kind"] = ["invalid"] });
            if (r.Color is not null) f.Color = FrameworkColors.Valid(r.Color) ? r.Color : throw new ValidationFailedException(new Dictionary<string, string[]> { ["color"] = ["invalid"] });
            if (await db.Frameworks.AnyAsync(x => x.Id != f.Id && x.Short == f.Short && x.Version == f.Version, c)) throw new ConflictException("framework_exists");
            f.RowVersion++;
            await db.SaveChangesAsync(c);
            audit.Record("framework.updated", "framework", f.Id.ToString(), before, new { f.Short, f.NameEn, f.NameAr, f.AuthorityEn, f.AuthorityAr, f.Version, f.Kind, f.Color });
            coverage.Forget();
            return (await GetAsync(f.Id, c))!;
        }, ct);

    /// <summary>CMP-03: (de)activation never touches mappings; inactive frameworks drop out of the heatmap, gaps and KPIs.</summary>
    public Task<FrameworkInfo> SetActiveAsync(Guid id, bool active, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            access.RequireManage();
            var f = await db.Frameworks.FirstOrDefaultAsync(x => x.Id == id && x.SupersededById == null, c) ?? throw new NotFoundException("framework_not_found");
            if (f.Active != active)
            {
                f.Active = active;
                f.RowVersion++;
                await db.SaveChangesAsync(c);
                audit.Record(active ? "framework.activated" : "framework.deactivated", "framework", f.Id.ToString(), new { active = !active }, new { active });
                outbox.Publish(new FrameworkActivated(f.Id, active));
                await coverage.RecomputeAsync(c);
                var docIds = await (from m in db.Mappings join ctl in db.Controls on m.ControlId equals ctl.Id where ctl.FrameworkId == f.Id select m.DocumentId).Distinct().ToListAsync(c);
                await tags.SyncAsync(docIds, c);
            }
            coverage.Forget();
            return (await GetAsync(f.Id, c))!;
        }, ct);

    public Task<DomainInfo> AddDomainAsync(Guid frameworkId, DomainRequest r, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            access.RequireManage();
            var f = await db.Frameworks.FirstOrDefaultAsync(x => x.Id == frameworkId && x.SupersededById == null, c) ?? throw new NotFoundException("framework_not_found");
            var en = Texts.Clean(r.NameEn, 200); var ar = Texts.Clean(r.NameAr, 200);
            if (en is null && ar is null) throw new ValidationFailedException(new Dictionary<string, string[]> { ["nameEn"] = ["required"] });
            var code = Texts.Clean(r.Code, 40) ?? ImportRules.DomainCode(en ?? ar!);
            if (await db.Domains.AnyAsync(d => d.FrameworkId == f.Id && d.Code.ToLower() == code.ToLower(), c)) throw new ConflictException("domain_exists");
            var sort = await db.Domains.Where(d => d.FrameworkId == f.Id).Select(d => (int?)d.Sort).MaxAsync(c) ?? -1;
            var d = new FrameworkDomain { Id = Guid.CreateVersion7(), FrameworkId = f.Id, Code = code, NameEn = en, NameAr = ar, Sort = sort + 1 };
            db.Domains.Add(d);
            await db.SaveChangesAsync(c);
            audit.Record("framework.domain_added", "framework", f.Id.ToString(), null, new { d.Code, d.NameEn, d.NameAr });
            coverage.Forget();
            return new DomainInfo(d.Id, d.Code, d.NameEn, d.NameAr, d.Sort, 0, 0);
        }, ct);

    public Task<ControlInfo> AddControlAsync(Guid frameworkId, ControlRequest r, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            access.RequireManage();
            var f = await db.Frameworks.FirstOrDefaultAsync(x => x.Id == frameworkId && x.SupersededById == null, c) ?? throw new NotFoundException("framework_not_found");
            var ctl = new Control { Id = Guid.CreateVersion7(), FrameworkId = f.Id };
            await ApplyAsync(ctl, r, isNew: true, c);
            ctl.Sort = (await db.Controls.Where(x => x.FrameworkId == f.Id).Select(x => (int?)x.Sort).MaxAsync(c) ?? -1) + 1;
            db.Controls.Add(ctl);
            await db.SaveChangesAsync(c);
            audit.Record("control.created", "control", ctl.Id.ToString(), null, new { ctl.Code, f.Short });
            await coverage.RecomputeAsync(c);
            return ControlInfoOf(ctl, await coverage.ModelAsync(c));
        }, ct);

    public Task<ControlInfo> PatchControlAsync(Guid frameworkId, Guid controlId, ControlRequest r, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            access.RequireManage();
            var ctl = await db.Controls.FirstOrDefaultAsync(x => x.Id == controlId && x.FrameworkId == frameworkId, c) ?? throw new NotFoundException("control_not_found");
            var before = new { ctl.Code, ctl.DomainId, ctl.TitleEn, ctl.TitleAr, ctl.TextEn, ctl.TextAr };
            var oldCode = ctl.Code;
            await ApplyAsync(ctl, r, isNew: false, c);
            ctl.RowVersion++;
            await db.SaveChangesAsync(c);
            audit.Record("control.updated", "control", ctl.Id.ToString(), before, new { ctl.Code, ctl.DomainId, ctl.TitleEn, ctl.TitleAr, ctl.TextEn, ctl.TextAr });
            if (oldCode != ctl.Code) await tags.SyncAsync(await db.Mappings.Where(m => m.ControlId == ctl.Id).Select(m => m.DocumentId).ToListAsync(c), c);
            await coverage.RecomputeAsync(c);
            return ControlInfoOf(ctl, await coverage.ModelAsync(c));
        }, ct);

    /// <summary>Delete only while nothing maps to the control; otherwise it is marked removed and its mappings are kept for the record.</summary>
    public Task<string> DeleteControlAsync(Guid frameworkId, Guid controlId, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            access.RequireManage();
            var ctl = await db.Controls.FirstOrDefaultAsync(x => x.Id == controlId && x.FrameworkId == frameworkId, c) ?? throw new NotFoundException("control_not_found");
            var mapped = await db.Mappings.Where(m => m.ControlId == ctl.Id).Select(m => m.DocumentId).Distinct().ToListAsync(c);
            string outcome;
            if (mapped.Count == 0)
            {
                db.Equivalences.RemoveRange(await db.Equivalences.Where(e => e.ControlA == ctl.Id || e.ControlB == ctl.Id).ToListAsync(c));
                db.Suggestions.RemoveRange(await db.Suggestions.Where(s => s.ControlId == ctl.Id).ToListAsync(c));
                db.Controls.Remove(ctl);
                outcome = "deleted";
            }
            else
            {
                ctl.Status = ControlStatuses.Removed;
                ctl.RowVersion++;
                outcome = "removed";
            }
            await db.SaveChangesAsync(c);
            audit.Record(outcome == "deleted" ? "control.deleted" : "control.removed", "control", ctl.Id.ToString(), new { ctl.Code }, null);
            await tags.SyncAsync(mapped, c);
            await coverage.RecomputeAsync(c);
            return outcome;
        }, ct);

    private async Task ApplyAsync(Control ctl, ControlRequest r, bool isNew, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (isNew || r.Code is not null)
        {
            var code = Texts.Clean(r.Code, 40);
            if (code is null) errors["code"] = ["required"];
            else if (!ImportRules.ValidCode(code)) errors["code"] = ["invalid"];
            else
            {
                if (await db.Controls.AnyAsync(x => x.FrameworkId == ctl.FrameworkId && x.Id != ctl.Id && x.Code.ToLower() == code.ToLower(), ct)) throw new ConflictException("control_code_exists");
                ctl.Code = code;
            }
        }
        if (isNew || r.DomainId is not null)
        {
            if (r.DomainId is not { } did || !await db.Domains.AnyAsync(d => d.Id == did && d.FrameworkId == ctl.FrameworkId, ct)) errors["domainId"] = ["required"];
            else ctl.DomainId = did;
        }
        if (isNew || r.TitleEn is not null) ctl.TitleEn = Texts.Clean(r.TitleEn, ImportRules.MaxTitle);
        if (isNew || r.TitleAr is not null) ctl.TitleAr = Texts.Clean(r.TitleAr, ImportRules.MaxTitle);
        if (isNew || r.TextEn is not null) ctl.TextEn = Texts.Clean(r.TextEn, ImportRules.MaxText);
        if (isNew || r.TextAr is not null) ctl.TextAr = Texts.Clean(r.TextAr, ImportRules.MaxText);
        if (ctl.TitleEn is null && ctl.TitleAr is null) errors["titleEn"] = ["required"];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
    }
}
