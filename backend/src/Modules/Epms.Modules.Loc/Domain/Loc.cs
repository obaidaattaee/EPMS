using System.Security.Cryptography;
using System.Text;
using Epms.Kernel.Data;
using Epms.Modules.Versions.Domain;

namespace Epms.Modules.Loc.Domain;

public sealed class Translation : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public Guid VersionId { get; set; }
    public string Language { get; set; } = "";
    public Guid VariantId { get; set; }
    public string Status { get; set; } = TranslationStatuses.InProgress;
    public bool Required { get; set; } = true;
    public Guid? MarkedCurrentBy { get; set; }
    public DateTimeOffset? MarkedCurrentAt { get; set; }
    public DateTimeOffset? SyncedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public long Version { get; set; } = 1;
    public List<ClauseSync> Clauses { get; set; } = [];
}

public sealed class ClauseSync : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid TranslationId { get; set; }
    public string StableKey { get; set; } = "";
    public string State { get; set; } = SyncStates.Untranslated;
    public string? MasterHashAtSync { get; set; }
    public string? MasterChange { get; set; }
    public string? MasterTextAtSync { get; set; }
    public string? TranslationHashAtFlag { get; set; }
    public string? AiInteractionId { get; set; }
    public Guid? ResolvedBy { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public string? Resolution { get; set; }

    public bool Flagged => State is SyncStates.Outdated or SyncStates.AiPending or SyncStates.Untranslated;
}

/// <summary>Per-language translation status (M06 §3). "missing" means there is no translation row.</summary>
public static class TranslationStatuses
{
    public const string Missing = "missing", InProgress = "in_progress", Outdated = "outdated", Current = "current";

    /// <summary>The worst status first: drives the document's Documents-list column across required languages.</summary>
    public static int Rank(string s) => s switch { Missing => 0, Outdated => 1, InProgress => 2, _ => 3 };
}

public static class SyncStates
{
    public const string Untranslated = "untranslated", Current = "current", Outdated = "outdated", AiPending = "ai_pending";
}

public static class MasterChanges
{
    public const string Added = "added", Modified = "modified", Removed = "removed";
}

public static class Resolutions
{
    public const string Updated = "updated", Confirmed = "confirmed", AiAccepted = "ai_accepted";
}

/// <summary>
/// The hash a clause is compared by (LOC-03): SHA-256 of the text normalised like M05's compare (NFC, tatweel removed, whitespace
/// collapsed). Fixing a double space or moving a clause therefore never flags a translation.
/// </summary>
public static class ClauseHash
{
    public static string Of(string? text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(DiffText.Normalize(text))));

    public static bool IsEmpty(string? text) => DiffText.Normalize(text).Length == 0;
}

/// <summary>Status from clause states (M06 §5 rule 4). "current" needs the explicit Mark translation current (BR-19).</summary>
public static class StatusCalc
{
    public static string Compute(IEnumerable<string> states, bool markedCurrent)
    {
        var list = states.ToList();
        if (list.Any(s => s is SyncStates.Outdated or SyncStates.AiPending)) return TranslationStatuses.Outdated;
        if (list.Any(s => s == SyncStates.Untranslated)) return TranslationStatuses.InProgress;
        return markedCurrent ? TranslationStatuses.Current : TranslationStatuses.InProgress;
    }
}

public sealed record MasterClause(string Key, string Text);

/// <summary>What a sync changed: newly flagged keys (one Loc.ClausesFlagged per batch).</summary>
public sealed record SyncResult(IReadOnlyList<string> Flagged, bool Changed);

/// <summary>
/// Compares the master's clauses with a translation's sync rows (M06 §5 rule 2). Idempotent: a second run with the same master
/// changes nothing. Pure renumbering or moves keep their keys and so never flag.
/// </summary>
public static class MasterSync
{
    public static SyncResult Apply(Translation t, IReadOnlyList<MasterClause> master, IReadOnlyDictionary<string, string> translationTexts, DateTimeOffset now)
    {
        var flagged = new List<string>();
        var changed = false;
        var rows = t.Clauses.ToDictionary(c => c.StableKey, StringComparer.Ordinal);
        var masterKeys = new HashSet<string>(master.Select(m => m.Key), StringComparer.Ordinal);
        string TrHash(string key) => ClauseHash.Of(translationTexts.GetValueOrDefault(key));

        foreach (var m in master)
        {
            var hash = ClauseHash.Of(m.Text);
            if (!rows.TryGetValue(m.Key, out var row))
            {
                if (ClauseHash.IsEmpty(m.Text))
                {
                    // An empty master clause has nothing to translate yet; it flags as modified once the master writes it.
                    t.Clauses.Add(new ClauseSync { TenantId = t.TenantId, TranslationId = t.Id, StableKey = m.Key, State = SyncStates.Current, MasterHashAtSync = hash, MasterTextAtSync = "" });
                    changed = true;
                    continue;
                }
                t.Clauses.Add(new ClauseSync
                {
                    TenantId = t.TenantId, TranslationId = t.Id, StableKey = m.Key, State = SyncStates.Untranslated, MasterChange = MasterChanges.Added,
                    MasterHashAtSync = null, MasterTextAtSync = null, TranslationHashAtFlag = TrHash(m.Key),
                });
                flagged.Add(m.Key);
                changed = true;
                continue;
            }
            switch (row.State)
            {
                case SyncStates.Current or SyncStates.AiPending when row.MasterHashAtSync != hash:
                    row.State = SyncStates.Outdated;
                    row.MasterChange = MasterChanges.Modified;
                    row.TranslationHashAtFlag = TrHash(m.Key);
                    row.Resolution = null; row.ResolvedBy = null; row.ResolvedAt = null;
                    flagged.Add(m.Key);
                    changed = true;
                    break;
                case SyncStates.Outdated when row.MasterChange == MasterChanges.Removed:
                    // The clause came back to the master: compare it like any other.
                    row.MasterChange = row.MasterHashAtSync == hash ? null : MasterChanges.Modified;
                    if (row.MasterChange is null) row.State = SyncStates.Current;
                    changed = true;
                    break;
                case SyncStates.Outdated when row.MasterHashAtSync == hash && row.MasterChange == MasterChanges.Modified:
                    // The master was changed back to the text the translation matched: nothing left to do.
                    row.State = SyncStates.Current;
                    row.MasterChange = null;
                    changed = true;
                    break;
            }
        }

        foreach (var row in t.Clauses.ToList())
        {
            if (masterKeys.Contains(row.StableKey)) continue;
            if (row.MasterChange == MasterChanges.Removed) continue; // already flagged, or kept on purpose
            if (row.State == SyncStates.Untranslated || !translationTexts.ContainsKey(row.StableKey))
            {
                // Nothing translated for a clause that's gone: just drop the row.
                t.Clauses.Remove(row);
                changed = true;
                continue;
            }
            row.State = SyncStates.Outdated;
            row.MasterChange = MasterChanges.Removed;
            row.TranslationHashAtFlag = TrHash(row.StableKey);
            row.Resolution = null; row.ResolvedBy = null; row.ResolvedAt = null;
            flagged.Add(row.StableKey);
            changed = true;
        }

        if (flagged.Count > 0) { t.MarkedCurrentBy = null; t.MarkedCurrentAt = null; }
        if (changed) t.SyncedAt = now;
        return new SyncResult(flagged, changed);
    }

    /// <summary>A row is in sync with the master text it now matches (used by resolve actions and seeding).</summary>
    public static void Resolve(ClauseSync row, string masterText, string resolution, Guid by, DateTimeOffset at)
    {
        row.State = SyncStates.Current;
        row.MasterChange = null;
        row.MasterHashAtSync = ClauseHash.Of(masterText);
        row.MasterTextAtSync = masterText;
        row.TranslationHashAtFlag = null;
        row.AiInteractionId = null;
        row.Resolution = resolution;
        row.ResolvedBy = by;
        row.ResolvedAt = at;
    }
}

public sealed record GateResult(bool Allowed, string Rule, IReadOnlyList<string> BlockingLanguages, IReadOnlyList<string> BannerLanguages);

/// <summary>Publication gate (LOC-04, M06 §5 rule 7). Only required languages block; a non-required language never does.</summary>
public static class PublishGate
{
    public static GateResult Evaluate(string rule, IReadOnlyCollection<string> requiredLanguages, IReadOnlyDictionary<string, string> statusByLanguage)
    {
        var notCurrent = requiredLanguages.Where(l => statusByLanguage.GetValueOrDefault(l, TranslationStatuses.Missing) != TranslationStatuses.Current)
            .OrderBy(l => l, StringComparer.Ordinal).ToList();
        return rule == "all_translations_current"
            ? new GateResult(notCurrent.Count == 0, rule, notCurrent, [])
            : new GateResult(true, rule, [], notCurrent);
    }
}

public sealed record ReaderResolution(string Language, bool IsFallback, bool IsOutdated, string? Notice, IReadOnlyList<string> Available);

/// <summary>
/// What a reader sees (LOC-05, M06 §5 rule 8): the requested or preferred language when that variant exists (with banner B when it
/// isn't current), else the master with notice A.
/// </summary>
public static class ReaderLanguage
{
    public const string NoticeMasterOnly = "master_only", NoticeOutdated = "translation_outdated";

    public static ReaderResolution Resolve(string? requested, string preferred, string master, IReadOnlyDictionary<string, string> translationStatus)
    {
        var available = new List<string> { master };
        available.AddRange(translationStatus.Keys.Where(k => k != master).OrderBy(k => k, StringComparer.Ordinal));
        var want = string.IsNullOrWhiteSpace(requested) ? preferred : requested;
        if (want == master) return new ReaderResolution(master, false, false, null, available);
        if (translationStatus.TryGetValue(want, out var status))
        {
            var outdated = status != TranslationStatuses.Current;
            return new ReaderResolution(want, false, outdated, outdated ? NoticeOutdated : null, available);
        }
        return new ReaderResolution(master, true, false, NoticeMasterOnly, available);
    }
}
