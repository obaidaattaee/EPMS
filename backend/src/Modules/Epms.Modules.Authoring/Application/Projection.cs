using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Epms.Modules.Authoring.Domain;
using Epms.Modules.Authoring.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Authoring.Application;

internal sealed record ProjectionChange(IReadOnlyList<string> Added, IReadOnlyList<string> Removed, bool Reordered)
{
    public bool Any => Added.Count > 0 || Removed.Count > 0 || Reordered;
}

/// <summary>Rebuilds a variant's clause projection and re-anchors its comment threads after a save.</summary>
internal static class Projection
{
    public static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    public static string Hash(JsonObject json) => Hash(Encoding.UTF8.GetBytes(json.ToJsonString()));

    /// <param name="editor">The user whose save this is (with <paramref name="at"/>): clauses whose content or number differs from the previous
    /// projection are stamped with them (G-M05-2); unchanged clauses keep their stamp. Null for system rebuilds (create, clone, seed).</param>
    public static async Task<ProjectionChange> ApplyAsync(AutDbContext db, ContentVariant v, JsonObject json, CancellationToken ct,
        Guid? editor = null, DateTimeOffset? at = null)
    {
        var rows = ContentModel.Project(json);
        var before = await db.Clauses.Where(c => c.VariantId == v.Id).OrderBy(c => c.Order).ToListAsync(ct);
        var oldKeys = before.Select(c => c.StableKey).ToList();
        var newKeys = rows.Select(r => r.StableKey).ToList();
        if (before.Count > 0)
        {
            db.Clauses.RemoveRange(before);
            await db.SaveChangesAsync(ct); // the key is (variant, stable_key): delete before re-inserting the same keys
        }
        var previous = before.GroupBy(c => c.StableKey).ToDictionary(g => g.Key, g => g.First());
        db.Clauses.AddRange(rows.Select(r =>
        {
            var p = previous.GetValueOrDefault(r.StableKey);
            var changed = p is null ? editor is not null : p.Html != r.Html || p.IsHeading != r.IsHeading;
            return new ClauseProjection
            {
                VariantId = v.Id, StableKey = r.StableKey, SectionKey = r.SectionKey, Number = r.Number, IsHeading = r.IsHeading,
                TextPlain = r.TextPlain, Html = r.Html, AiSuggested = r.AiSuggested, Order = r.Order,
                ChangedBy = changed && editor is not null ? editor : p?.ChangedBy,
                ChangedAt = changed && editor is not null ? at : p?.ChangedAt,
            };
        }));
        v.WordCount = ContentModel.WordCount(json);
        v.ClauseCount = rows.Count(r => !r.IsHeading);

        // Threads follow their comment mark; when the anchored text is gone the thread is detached (never lost).
        var anchored = rows.SelectMany(r => r.ThreadIds.Select(t => (Thread: t, r.StableKey))).GroupBy(x => x.Thread)
            .ToDictionary(g => g.Key, g => g.First().StableKey);
        foreach (var th in await db.Threads.Where(t => t.VariantId == v.Id).ToListAsync(ct))
        {
            if (anchored.TryGetValue(th.Id.ToString(), out var key)) { th.ClauseKey = key; th.Detached = false; }
            else th.Detached = true;
        }

        var added = newKeys.Except(oldKeys).ToList();
        var removed = oldKeys.Except(newKeys).ToList();
        var reordered = !newKeys.Intersect(oldKeys).SequenceEqual(oldKeys.Intersect(newKeys));
        return new ProjectionChange(added, removed, reordered);
    }
}
