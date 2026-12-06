using Epms.Kernel.Time;
using Epms.Kernel.Data;
using Epms.Kernel.Tenancy;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Loc.Domain;
using Epms.Modules.Loc.Infrastructure;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Loc.Application;

/// <summary>
/// Demo translation state (M06 §11). Every seeded version with an Arabic variant gets a translation marked current by the document owner,
/// except: POL-IT-0012 v4.0 (3.2 and 3.4 changed in the master, 3.5 new), and PRC-IS-0007 and POL-HR-0008 whose published Arabic lags the
/// English on two clauses. Documents whose translation is "missing" have no Arabic variant (Authoring's seed).
/// </summary>
internal static class LocSeeder
{
    /// <summary>The 3.4 wording the Arabic was translated from, before "or browser extensions" was added (mock <c>en_new</c>).</summary>
    private const string C34Old = "Users must not install unapproved software on company devices.";
    private const string C32Old = "Users must protect their credentials, must not share passwords, and must use multi-factor authentication wherever it is available.";

    public static async Task SeedAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        if (tenant.Slug != "nour") return;
        var db = sp.GetRequiredService<LocDbContext>();
        if (await db.Translations.AnyAsync(ct)) return;
        var docs = sp.GetRequiredService<IDocumentCatalogue>();
        var versions = sp.GetRequiredService<IVersionQueries>();
        var store = sp.GetRequiredService<IContentStore>();
        var svc = sp.GetRequiredService<TranslationService>();
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var now = sp.GetRequiredService<IClock>().UtcNow;

        foreach (var id in await docs.ListIdsAsync(ct))
        {
            var d = await docs.GetAsync(id, ct);
            if (d is null) continue;
            var list = (await versions.ListAsync(id, ct)).Reverse().ToList(); // oldest first, so a new version can copy its base
            if (list.Count == 0) continue;
            foreach (var v in list)
            {
                await svc.SyncAsync(new TranslationService.Ctx(v, d), ct);
                db.ChangeTracker.Clear();
                var master = (await store.GetClausesAsync(v.Id, d.MasterLanguage, ct)).ToList();
                var flags = FlagsFor(d.Code, v, master);
                var at = v.PublishedAt ?? v.SubmittedAt ?? v.LastSavedAt ?? v.CreatedAt;
                await uow.ExecuteAsync(async c =>
                {
                    foreach (var tr in await db.Translations.Include(x => x.Clauses).Where(x => x.VersionId == v.Id).ToListAsync(c))
                    {
                        var texts = (await store.GetClausesAsync(v.Id, tr.Language, c)).GroupBy(x => x.StableKey).ToDictionary(g => g.Key, g => g.First().TextPlain);
                        Rebuild(tr, master, texts, flags, d.OwnerId, at);
                        tr.Status = StatusCalc.Compute(tr.Clauses.Select(x => x.State), tr.MarkedCurrentAt is not null);
                        tr.SyncedAt = now;
                    }
                }, ct);
                db.ChangeTracker.Clear();
            }
            await svc.PushDocumentStatusAsync((await docs.GetAsync(id, ct))!, ct);
        }
    }

    /// <summary>Clause keys to flag in a version, with the master text the translation still matches (null: never translated).</summary>
    private static Dictionary<string, string?> FlagsFor(string code, DocumentVersionInfo v, IReadOnlyList<ClauseInfo> master)
    {
        var flags = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (code == "POL-IT-0012" && v.Label == "4.0")
        {
            flags["c3-2"] = C32Old;
            flags["c3-4"] = C34Old;
            flags["c3-5"] = null;
        }
        else if (code is "PRC-IS-0007" or "POL-HR-0008" && v.Status == "published")
        {
            // The last two clauses gained wording in English after the Arabic was done.
            foreach (var c in master.Where(x => !x.IsHeading).TakeLast(2))
            {
                var words = c.TextPlain.TrimEnd('.').Split(' ', StringSplitOptions.RemoveEmptyEntries);
                flags[c.StableKey] = words.Length > 6 ? string.Join(' ', words[..^3]) + "." : c.TextPlain + " (draft)";
            }
        }
        return flags;
    }

    private static void Rebuild(Translation tr, IReadOnlyList<ClauseInfo> master, IReadOnlyDictionary<string, string> texts,
        IReadOnlyDictionary<string, string?> flags, Guid owner, DateTimeOffset at)
    {
        var keys = master.Select(m => m.StableKey).ToHashSet(StringComparer.Ordinal);
        foreach (var extra in tr.Clauses.Where(x => !keys.Contains(x.StableKey)).ToList()) tr.Clauses.Remove(extra);
        foreach (var m in master)
        {
            var row = tr.Clauses.FirstOrDefault(x => x.StableKey == m.StableKey);
            if (row is null) tr.Clauses.Add(row = new ClauseSync { TranslationId = tr.Id, StableKey = m.StableKey });
            var text = texts.GetValueOrDefault(m.StableKey);
            if (flags.TryGetValue(m.StableKey, out var old))
            {
                row.Resolution = null; row.ResolvedBy = null; row.ResolvedAt = null; row.AiInteractionId = null;
                row.TranslationHashAtFlag = ClauseHash.Of(text);
                if (old is null)
                {
                    row.State = SyncStates.Untranslated; row.MasterChange = MasterChanges.Added; row.MasterHashAtSync = null; row.MasterTextAtSync = null;
                }
                else
                {
                    row.State = SyncStates.Outdated; row.MasterChange = MasterChanges.Modified;
                    row.MasterHashAtSync = ClauseHash.Of(old); row.MasterTextAtSync = old;
                }
            }
            else if (ClauseHash.IsEmpty(text) && !ClauseHash.IsEmpty(m.TextPlain))
            {
                row.State = SyncStates.Untranslated; row.MasterChange = null; row.MasterHashAtSync = null; row.MasterTextAtSync = null;
                row.TranslationHashAtFlag = ClauseHash.Of(text);
            }
            else
            {
                MasterSync.Resolve(row, m.TextPlain, Resolutions.Updated, owner, at);
            }
        }
        if (tr.Clauses.Any(x => x.Flagged)) { tr.MarkedCurrentBy = null; tr.MarkedCurrentAt = null; }
        else { tr.MarkedCurrentBy = owner; tr.MarkedCurrentAt = at; }
    }
}
