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

    public static async Task<ProjectionChange> ApplyAsync(AutDbContext db, ContentVariant v, JsonObject json, CancellationToken ct)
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
        db.Clauses.AddRange(rows.Select(r => new ClauseProjection
        {
            VariantId = v.Id, StableKey = r.StableKey, SectionKey = r.SectionKey, Number = r.Number, IsHeading = r.IsHeading,
            TextPlain = r.TextPlain, Html = r.Html, AiSuggested = r.AiSuggested, Order = r.Order,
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
