using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Modules.Vio.Contracts;
using Epms.Modules.Vio.Domain;
using Epms.Modules.Vio.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Vio.Application;

/// <summary>Anonymised aggregates (VIO-04). System scope, but only counts leave this class.</summary>
internal sealed class ViolationStats(VioDbContext db, VioScope scope) : IViolationStats
{
    public Task<IReadOnlyList<CountBucket>> ByCategoryAsync(StatsPeriod p, CancellationToken ct) => scope.AsSystemAsync<IReadOnlyList<CountBucket>>(async c =>
    {
        var counts = await db.Cases.AsNoTracking().Where(x => x.OpenedAt >= p.From && x.OpenedAt < p.To)
            .GroupBy(x => x.CategoryId).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(c);
        var cats = await db.Categories.AsNoTracking().ToDictionaryAsync(x => x.Id, c);
        var byKey = counts.Select(x => (Key: cats.GetValueOrDefault(x.Key)?.Key ?? KAnonymity.Other, x.Count)).ToList();
        return KAnonymity.Bucket(byKey).Select(b => cats.Values.FirstOrDefault(k => k.Key == b.Key) is { } cat
            ? new CountBucket(b.Key, cat.NameEn, cat.NameAr, b.Count) : new CountBucket(KAnonymity.Other, "Other", "أخرى", b.Count)).ToList();
    }, ct);

    public Task<IReadOnlyList<MonthCount>> ByMonthAsync(StatsPeriod p, CancellationToken ct) => scope.AsSystemAsync<IReadOnlyList<MonthCount>>(async c =>
    {
        var opened = await db.Cases.AsNoTracking().Where(x => x.OpenedAt >= p.From && x.OpenedAt < p.To).Select(x => x.OpenedAt).ToListAsync(c);
        var months = new List<MonthCount>();
        for (var m = new DateTimeOffset(p.From.Year, p.From.Month, 1, 0, 0, 0, TimeSpan.Zero); m < p.To; m = m.AddMonths(1))
            months.Add(new MonthCount(m.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture),
                opened.Count(o => o.UtcDateTime.Year == m.Year && o.UtcDateTime.Month == m.Month)));
        return months;
    }, ct);

    public Task<IReadOnlyList<CountBucket>> ByDocumentAsync(StatsPeriod p, CancellationToken ct) => scope.AsSystemAsync<IReadOnlyList<CountBucket>>(async c =>
    {
        var counts = await db.Cases.AsNoTracking().Where(x => x.OpenedAt >= p.From && x.OpenedAt < p.To && x.DocumentCode != null)
            .GroupBy(x => x.DocumentCode!).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(c);
        return KAnonymity.Bucket(counts.Select(x => (x.Key, x.Count)))
            .Select(b => b.Key == KAnonymity.Other ? new CountBucket(b.Key, "Other", "أخرى", b.Count) : new CountBucket(b.Key, b.Key, b.Key, b.Count)).ToList();
    }, ct);

    public Task<OutcomeRates> OutcomeRatesAsync(StatsPeriod p, CancellationToken ct) => scope.AsSystemAsync(async c =>
    {
        var closed = await db.Cases.AsNoTracking().Where(x => x.ClosedAt >= p.From && x.ClosedAt < p.To).Select(x => x.Status).ToListAsync(c);
        var sub = closed.Count(s => s == CaseStatus.ClosedSub);
        // Under k closed cases a rate would identify outcomes: report the counts as zero until there are enough.
        if (closed.Count < KAnonymity.K) return new OutcomeRates(closed.Count, 0, 0, 0);
        return new OutcomeRates(closed.Count, sub, closed.Count - sub, Math.Round(100.0 * sub / closed.Count, 1));
    }, ct);
}

/// <summary>VIO-05 payload builder (M20 does the push). Only selected fields; the reporter is never a field.</summary>
internal sealed class CaseExportService(VioDbContext db, VioScope scope, VioAccess access, CaseCipher cipher, SettingsReader settings, IAuditWriter audit) : ICaseExportService
{
    public IReadOnlyList<string> AvailableFields { get; } = ["ref", "category", "status", "severity", "opened_at", "document", "description"];

    public Task<IReadOnlyDictionary<string, string?>> BuildPayloadAsync(Guid caseId, CancellationToken ct)
    {
        access.RequireManage();
        return scope.AsUserAsync<IReadOnlyDictionary<string, string?>>(access.Me, async c =>
        {
            var x = await db.Cases.AsNoTracking().FirstOrDefaultAsync(k => k.Id == caseId, c) ?? throw new NotFoundException("case_not_found");
            var s = await settings.GetAsync(c);
            var cat = await db.Categories.AsNoTracking().FirstAsync(k => k.Id == x.CategoryId, c);
            var all = new Dictionary<string, Func<Task<string?>>>
            {
                ["ref"] = () => Task.FromResult<string?>(x.Ref), ["category"] = () => Task.FromResult<string?>(cat.NameEn),
                ["status"] = () => Task.FromResult<string?>(x.Status), ["severity"] = () => Task.FromResult(x.Severity),
                ["opened_at"] = () => Task.FromResult<string?>(x.OpenedAt.ToString("O")), ["document"] = () => Task.FromResult(x.DocumentCode),
                ["description"] = async () => await cipher.DecryptAsync(x.Description, c),
            };
            var payload = new Dictionary<string, string?>();
            foreach (var f in s.ItsmFields.Where(all.ContainsKey)) payload[f] = await all[f]();
            audit.Record("case.exported", "violation_case", x.Id.ToString(), after: new { fields = payload.Keys.ToList() });
            return payload;
        }, ct);
    }
}
