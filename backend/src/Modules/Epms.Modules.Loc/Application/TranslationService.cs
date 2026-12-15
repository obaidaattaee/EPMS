using System.Text.Json.Nodes;
using Epms.Kernel.Time;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Loc.Contracts;
using Epms.Modules.Loc.Domain;
using Epms.Modules.Loc.Infrastructure;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Versions.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Epms.Modules.Loc.Application;

/// <param name="Inline">The cell's inline rich text (marks, links, footnotes) for the translation editor and the master view (G-M06-2).</param>
public sealed record GridCell(string Text, string Html, string Dir, string Lang, JsonArray? Inline = null);
public sealed record GridRow(string StableKey, string Number, bool Heading, string? SectionKey, GridCell Master, GridCell Translation, string State,
    string? MasterChange, IReadOnlyList<DiffToken> MasterDiffTokens, bool EditedSinceFlag, string? Resolution);
public sealed record TranslationGrid(Guid TranslationId, Guid DocumentId, string Code, Guid VersionId, string VersionLabel, string VersionStatus,
    string MasterLanguage, string Language, string Status, bool ReadOnly, bool Locked, bool CanEdit, long Etag, int Total, int Flagged,
    int Untranslated, int AiPending, int Pct, IReadOnlyList<GridRow> Rows);
public sealed record TranslationsOverview(Guid DocumentId, string Code, Guid VersionId, string VersionLabel, string VersionStatus, string MasterLanguage,
    bool CanEdit, bool Locked, IReadOnlyList<string> Startable, IReadOnlyList<LanguageStatus> Languages);

/// <summary>
/// Translations of a version (M06): keeps <c>loc.clause_sync</c> in step with the master, resolves flags, gates "current" (BR-19) and
/// answers status, the publication gate and the reader language for other modules.
/// </summary>
internal sealed class TranslationService(LocDbContext db, IUnitOfWork uow, IOutbox outbox, IClock clock, IAuditWriter audit, ICurrentUser me,
    IServiceProvider services, ILogger<TranslationService> log) : ITranslationStatus, ILocalizationGate, IReaderLanguage, ITranslationCommands
{
    // Resolved on use: Authoring and Lib resolve Loc's providers lazily too, so constructor dependencies would risk a cycle.
    private IContentStore Store => services.GetRequiredService<IContentStore>();
    private IVersionQueries Versions => services.GetRequiredService<IVersionQueries>();
    private IDocumentCatalogue Docs => services.GetRequiredService<IDocumentCatalogue>();
    private IVersionAccess Access => services.GetRequiredService<IVersionAccess>();

    private Guid Me => Guid.TryParse(me.UserId, out var id) ? id : throw new EpmsProblemException(401, "unauthenticated");

    internal sealed record Ctx(DocumentVersionInfo V, DocumentInfo D)
    {
        public IReadOnlyList<string> Required => D.Languages.Where(l => l != D.MasterLanguage).Distinct().ToList();
        public string Label => V.DisplayLabel;
    }

    internal async Task<Ctx> LoadAsync(Guid versionId, CancellationToken ct)
    {
        var v = await Versions.GetAsync(versionId, ct) ?? throw new NotFoundException("version_not_found");
        var d = await Docs.GetAsync(v.DocumentId, ct) ?? throw new NotFoundException("version_not_found");
        return new Ctx(v, d);
    }

    // ── Sync ─────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Creates missing translation rows (copied from the version this one is based on, M06 §5 rule 5) and compares a draft's master with
    /// every translation. Idempotent by hash: a run with an unchanged master writes nothing.
    /// </summary>
    internal async Task<List<Translation>> SyncAsync(Ctx c, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            (List<Translation> List, bool StatusChanged) r;
            try { r = await SyncOnceAsync(c, ct); }
            catch (DbUpdateException e) when (attempt < 2)
            {
                // A concurrent sync created or changed the same rows: start again from what's stored.
                log.LogInformation(e, "Translation sync of {VersionId} raced, retrying", c.V.Id);
                db.ChangeTracker.Clear();
                continue;
            }
            if (r.StatusChanged) await PushDocumentStatusAsync(c.D, ct);
            return r.List;
        }
    }

    private async Task<(List<Translation>, bool)> SyncOnceAsync(Ctx c, CancellationToken ct)
    {
        var languages = await services.GetRequiredService<IVersionContentSource>().GetLanguagesAsync(c.V.Id, ct);
        var targets = languages.Where(l => l != c.D.MasterLanguage).ToList();
        var stored = await db.Translations.AsNoTracking().Where(t => t.VersionId == c.V.Id).Select(t => t.Language).ToListAsync(ct);
        if (!c.V.IsDraft && targets.All(stored.Contains))
            return (await db.Translations.AsNoTracking().Include(t => t.Clauses).Where(t => t.VersionId == c.V.Id).ToListAsync(ct), false);

        var master = await MasterAsync(c.V.Id, c.D.MasterLanguage, ct);
        var texts = new Dictionary<string, IReadOnlyDictionary<string, string>>();
        foreach (var lang in targets) texts[lang] = await TextsAsync(c.V.Id, lang, ct);
        var now = clock.UtcNow;
        var statusChanged = false;
        var list = await uow.ExecuteAsync(async t =>
        {
            var rows = await db.Translations.Include(x => x.Clauses).Where(x => x.VersionId == c.V.Id).ToListAsync(t);
            foreach (var lang in targets.Where(l => rows.All(r => r.Language != l)))
            {
                var variant = await Store.GetVariantAsync(c.V.Id, lang, t);
                if (variant is null) continue;
                var tr = await CreateAsync(c, lang, variant.Id, master, texts[lang], now, t);
                db.Translations.Add(tr);
                rows.Add(tr);
                statusChanged = true;
            }
            foreach (var tr in rows)
            {
                var required = c.Required.Contains(tr.Language);
                var dirty = tr.Required != required;
                tr.Required = required;
                if (c.V.IsDraft && texts.TryGetValue(tr.Language, out var tx))
                {
                    var before = tr.Status;
                    var r = MasterSync.Apply(tr, master, tx, now);
                    tr.Status = StatusCalc.Compute(tr.Clauses.Select(s => s.State), tr.MarkedCurrentAt is not null);
                    if (r.Flagged.Count > 0) outbox.Publish(new ClausesFlagged(c.D.Id, c.V.Id, tr.Language, r.Flagged));
                    if (before != tr.Status)
                    {
                        outbox.Publish(new TranslationStatusChanged(c.D.Id, c.V.Id, tr.Language, tr.Status));
                        statusChanged = true;
                    }
                    dirty |= r.Changed;
                }
                if (dirty && db.Entry(tr).State != EntityState.Added) tr.Version++;
            }
            return rows;
        }, ct);
        return (list, statusChanged);
    }

    private async Task<Translation> CreateAsync(Ctx c, string lang, Guid variantId, IReadOnlyList<MasterClause> master,
        IReadOnlyDictionary<string, string> texts, DateTimeOffset now, CancellationToken ct)
    {
        var tr = new Translation
        {
            Id = Guid.CreateVersion7(), DocumentId = c.D.Id, VersionId = c.V.Id, Language = lang, VariantId = variantId,
            Required = c.Required.Contains(lang), CreatedAt = now, SyncedAt = now,
        };
        var basedOn = c.V.BasedOnVersionId is { } b
            ? await db.Translations.AsNoTracking().Include(x => x.Clauses).FirstOrDefaultAsync(x => x.VersionId == b && x.Language == lang, ct)
            : null;
        if (basedOn is not null)
        {
            // New version (M06 §5 rule 5): states are copied as they were; later master edits in the draft flag as usual.
            tr.MarkedCurrentBy = basedOn.MarkedCurrentBy;
            tr.MarkedCurrentAt = basedOn.MarkedCurrentAt;
            foreach (var s in basedOn.Clauses)
                tr.Clauses.Add(new ClauseSync
                {
                    TenantId = s.TenantId, TranslationId = tr.Id, StableKey = s.StableKey, State = s.State, MasterHashAtSync = s.MasterHashAtSync,
                    MasterChange = s.MasterChange, MasterTextAtSync = s.MasterTextAtSync, TranslationHashAtFlag = s.TranslationHashAtFlag,
                    AiInteractionId = s.AiInteractionId, ResolvedBy = s.ResolvedBy, ResolvedAt = s.ResolvedAt, Resolution = s.Resolution,
                });
        }
        else
        {
            // A variant that existed before M06 tracked it: a clause with text is taken as matching the master it sits next to.
            foreach (var m in master)
            {
                var text = texts.GetValueOrDefault(m.Key);
                tr.Clauses.Add(ClauseHash.IsEmpty(text) && !ClauseHash.IsEmpty(m.Text)
                    ? new ClauseSync { TranslationId = tr.Id, StableKey = m.Key, State = SyncStates.Untranslated, TranslationHashAtFlag = ClauseHash.Of(text) }
                    : new ClauseSync { TranslationId = tr.Id, StableKey = m.Key, State = SyncStates.Current, MasterHashAtSync = ClauseHash.Of(m.Text), MasterTextAtSync = m.Text });
            }
        }
        tr.Status = StatusCalc.Compute(tr.Clauses.Select(s => s.State), tr.MarkedCurrentAt is not null);
        return tr;
    }

    private async Task<IReadOnlyList<MasterClause>> MasterAsync(Guid versionId, string masterLanguage, CancellationToken ct) =>
        (await Store.GetClausesAsync(versionId, masterLanguage, ct)).Select(x => new MasterClause(x.StableKey, x.TextPlain)).ToList();

    private async Task<IReadOnlyDictionary<string, string>> TextsAsync(Guid versionId, string lang, CancellationToken ct)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var x in await Store.GetClausesAsync(versionId, lang, ct)) map.TryAdd(x.StableKey, x.TextPlain);
        return map;
    }

    /// <summary>Pushes the worst status across required languages of the working version to the Documents list column (M03).</summary>
    internal async Task PushDocumentStatusAsync(DocumentInfo d, CancellationToken ct)
    {
        var status = await ForDocumentAsync(d.Id, ct);
        if (status != d.TranslationStatus)
            await services.GetRequiredService<IDocumentLifecycle>().SetTranslationStatusAsync(d.Id, status, ct);
    }

    // ── Queries ──────────────────────────────────────────────────────────────────────────────────────────────────

    internal static LanguageStatus StatusOf(Translation t)
    {
        var total = t.Clauses.Count(c => c.MasterChange != MasterChanges.Removed);
        var current = t.Clauses.Count(c => c.State == SyncStates.Current && c.MasterChange != MasterChanges.Removed);
        var flagged = t.Clauses.Count(c => c.Flagged);
        return new LanguageStatus(t.Language, t.Status, t.Required, total, flagged, t.Clauses.Count(c => c.State == SyncStates.Untranslated),
            t.Clauses.Count(c => c.State == SyncStates.AiPending), total == 0 ? 0 : (int)Math.Floor(current * 100.0 / total), t.Id, t.MarkedCurrentAt);
    }

    public async Task<IReadOnlyList<LanguageStatus>> ForVersionAsync(Guid versionId, CancellationToken ct)
    {
        var c = await LoadAsync(versionId, ct);
        return StatusesFor(c, await SyncAsync(c, ct));
    }

    private static List<LanguageStatus> StatusesFor(Ctx c, IReadOnlyList<Translation> rows)
    {
        var list = rows.Select(StatusOf).ToList();
        foreach (var lang in c.Required.Where(l => list.All(s => s.Language != l)))
            list.Add(new LanguageStatus(lang, TranslationStatuses.Missing, true, 0, 0, 0, 0, 0, null, null));
        return [.. list.OrderBy(s => s.Language, StringComparer.Ordinal)];
    }

    public async Task<string> ForDocumentAsync(Guid documentId, CancellationToken ct)
    {
        var d = await Docs.GetAsync(documentId, ct) ?? throw new NotFoundException("document_not_found");
        var required = d.Languages.Where(l => l != d.MasterLanguage).Distinct().ToList();
        if (required.Count == 0) return TranslationStatuses.Current;
        var working = (await Versions.ListAsync(documentId, ct))
            .FirstOrDefault(v => v.Status is VersionStatuses.Draft or VersionStatuses.InReview or VersionStatuses.Approved or VersionStatuses.Published);
        working ??= (await Versions.ListAsync(documentId, ct)).FirstOrDefault(); // retired or archived: the last version
        if (working is null) return TranslationStatuses.Missing;
        var rows = await db.Translations.AsNoTracking().Where(t => t.VersionId == working.Id).Select(t => new { t.Language, t.Status }).ToListAsync(ct);
        return required.Select(l => rows.FirstOrDefault(r => r.Language == l)?.Status ?? TranslationStatuses.Missing)
            .OrderBy(TranslationStatuses.Rank).First();
    }

    public async Task<LocalizationGateResult> CanPublishAsync(Guid versionId, CancellationToken ct)
    {
        var c = await LoadAsync(versionId, ct);
        var rows = await SyncAsync(c, ct);
        var rule = (await services.GetRequiredService<IDocumentTypeCatalogue>().GetAsync(c.D.TypeCode, ct))?.PublishRule ?? PublishRules.MasterOnlyWithBanner;
        var r = PublishGate.Evaluate(rule, c.Required.ToList(), rows.ToDictionary(t => t.Language, t => t.Status));
        return new LocalizationGateResult(r.Allowed, r.Rule, r.BlockingLanguages, r.BannerLanguages);
    }

    public async Task<ReaderLanguageResult> ResolveAsync(Guid documentId, string? requestedLang, CancellationToken ct)
    {
        var d = await Docs.GetAsync(documentId, ct) ?? throw new NotFoundException("document_not_found");
        var version = await Versions.GetPublishedAsync(documentId, ct);
        var statuses = new Dictionary<string, string>(StringComparer.Ordinal);
        var outdatedKeys = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (version is not null)
        {
            foreach (var t in await SyncAsync(new Ctx(version, d), ct))
            {
                statuses[t.Language] = t.Status;
                outdatedKeys[t.Language] = [.. t.Clauses.Where(x => x.State is SyncStates.Outdated or SyncStates.AiPending or SyncStates.Untranslated).Select(x => x.StableKey)];
            }
        }
        var requested = requestedLang is "en" or "ar" ? requestedLang : null;
        var r = ReaderLanguage.Resolve(requested, me.PreferredLanguage is "ar" ? "ar" : "en", d.MasterLanguage, statuses);
        return new ReaderLanguageResult(r.Language, r.IsFallback, r.IsOutdated, r.Notice, d.MasterLanguage, r.Available,
            r.IsOutdated ? outdatedKeys.GetValueOrDefault(r.Language) ?? [] : []);
    }

    /// <summary>The Translations panel of a version: per-language status and the languages that can be started.</summary>
    internal async Task<TranslationsOverview> OverviewAsync(Guid versionId, CancellationToken ct)
    {
        var c = await LoadAsync(versionId, ct);
        if (!await Access.CanSeeAsync(versionId, ct)) throw new NotFoundException("version_not_found");
        var statuses = StatusesFor(c, await SyncAsync(c, ct));
        var canEdit = await Access.CanEditAsync(versionId, ct);
        var startable = canEdit && c.V.IsDraft ? statuses.Where(s => s.Status == TranslationStatuses.Missing).Select(s => s.Language).ToList() : [];
        return new TranslationsOverview(c.D.Id, c.D.Code, c.V.Id, c.Label, c.V.Status, c.D.MasterLanguage, canEdit, !c.V.IsDraft, startable, statuses);
    }

    /// <summary>The version a translator works on: the open draft or the version in review, else the version in force.</summary>
    internal async Task<TranslationsOverview> OverviewForDocumentAsync(Guid documentId, CancellationToken ct)
    {
        if (await Docs.GetForUserAsync(documentId, ct) is null) throw new NotFoundException("document_not_found");
        foreach (var v in await Versions.ListAsync(documentId, ct))
            if (v.Status is VersionStatuses.Draft or VersionStatuses.InReview or VersionStatuses.Approved or VersionStatuses.Published
                && await Access.CanSeeAsync(v.Id, ct))
                return await OverviewAsync(v.Id, ct);
        throw new NotFoundException("version_not_found");
    }

    internal async Task<TranslationGrid> GridAsync(Guid versionId, string lang, bool onlyFlagged, CancellationToken ct)
    {
        var c = await LoadAsync(versionId, ct);
        await RequireReviewerAsync(c, ct);
        var tr = (await SyncAsync(c, ct)).FirstOrDefault(t => t.Language == lang) ?? throw new NotFoundException("translation_not_found");
        var canEdit = await Access.CanEditAsync(versionId, ct);
        return await BuildGridAsync(c, tr, canEdit, onlyFlagged, ct);
    }

    private async Task<TranslationGrid> BuildGridAsync(Ctx c, Translation tr, bool canEdit, bool onlyFlagged, CancellationToken ct)
    {
        var master = await Store.GetClausesAsync(c.V.Id, c.D.MasterLanguage, ct);
        var translation = (await Store.GetClausesAsync(c.V.Id, tr.Language, ct)).GroupBy(x => x.StableKey).ToDictionary(g => g.Key, g => g.First());
        var sync = tr.Clauses.ToDictionary(x => x.StableKey, StringComparer.Ordinal);
        var rows = new List<GridRow>();
        var inline = new Dictionary<string, Dictionary<string, JsonArray>>
        {
            [tr.Language] = InlineContent.ByKey(await Store.GetCanonicalJsonAsync(c.V.Id, tr.Language, ct)),
            [c.D.MasterLanguage] = InlineContent.ByKey(await Store.GetCanonicalJsonAsync(c.V.Id, c.D.MasterLanguage, ct)),
        };
        GridCell Cell(ClauseInfo? x, string language) => new(x?.TextPlain ?? "", x?.Html ?? "", language == "ar" ? "rtl" : "ltr", language,
            x is not null ? inline[language].GetValueOrDefault(x.StableKey) : null);

        GridRow Row(string key, string number, bool heading, string? section, ClauseInfo? m, ClauseInfo? t, ClauseSync? s)
        {
            var state = s?.State ?? SyncStates.Current;
            IReadOnlyList<DiffToken> tokens = s is { MasterChange: MasterChanges.Modified } ? WordDiff.Diff(s.MasterTextAtSync, m?.TextPlain) : [];
            var edited = s is not null && s.TranslationHashAtFlag is { } h && h != ClauseHash.Of(t?.TextPlain) && !ClauseHash.IsEmpty(t?.TextPlain);
            return new GridRow(key, number, heading, section, Cell(m, c.D.MasterLanguage), Cell(t, tr.Language), state, s?.MasterChange, tokens, edited, s?.Resolution);
        }

        foreach (var m in master)
            rows.Add(Row(m.StableKey, m.Number, m.IsHeading, m.SectionKey, m, translation.GetValueOrDefault(m.StableKey), sync.GetValueOrDefault(m.StableKey)));
        // Clauses removed from the master stay listed until resolved, after the clause they followed in the translation.
        var translationOrder = translation.Keys.ToList();
        foreach (var s in tr.Clauses.Where(x => x.MasterChange == MasterChanges.Removed))
        {
            var t = translation.GetValueOrDefault(s.StableKey);
            var at = rows.Count;
            var idx = translationOrder.IndexOf(s.StableKey);
            for (var i = idx - 1; i >= 0; i--)
            {
                var found = rows.FindIndex(r => r.StableKey == translationOrder[i]);
                if (found >= 0) { at = found + 1; break; }
            }
            rows.Insert(at, Row(s.StableKey, t?.Number ?? "", t?.IsHeading ?? false, t?.SectionKey, null, t, s));
        }
        var st = StatusOf(tr);
        if (onlyFlagged) rows = [.. rows.Where(r => r.State != SyncStates.Current)];
        return new TranslationGrid(tr.Id, c.D.Id, c.D.Code, c.V.Id, c.Label, c.V.Status, c.D.MasterLanguage, tr.Language, tr.Status,
            !canEdit || !c.V.IsDraft, !c.V.IsDraft, canEdit, tr.Version, st.Total, st.Flagged, st.Untranslated, st.AiPending, st.Pct, rows);
    }

    /// <summary>The grid is for editors and reviewers (approvers, compliance, auditors); anyone else is refused (M06 cross-cutting).</summary>
    private async Task RequireReviewerAsync(Ctx c, CancellationToken ct)
    {
        if (!await Access.CanSeeAsync(c.V.Id, ct)) throw new NotFoundException("version_not_found");
        if (await Access.CanEditAsync(c.V.Id, ct) || await Access.CanReviewAsync(c.V.Id, ct)) return;
        throw new EpmsProblemException(403, "forbidden");
    }

    private async Task<Ctx> RequireEditAsync(Guid versionId, CancellationToken ct)
    {
        var c = await LoadAsync(versionId, ct);
        if (!await Access.CanSeeAsync(versionId, ct)) throw new NotFoundException("version_not_found");
        if (!await Access.CanEditAsync(versionId, ct)) throw new EpmsProblemException(403, "forbidden");
        if (!c.V.IsDraft) throw new ConflictException("version_locked");
        return c;
    }

    // ── Commands ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Start a translation (M06 §5 rule 1): a skeleton variant with the master's keys and no text, every row untranslated.</summary>
    internal async Task<TranslationGrid> StartAsync(Guid versionId, string lang, CancellationToken ct)
    {
        if (lang is not ("en" or "ar")) throw new ValidationFailedException(new Dictionary<string, string[]> { ["language"] = ["unknown"] });
        var c = await RequireEditAsync(versionId, ct);
        if (lang == c.D.MasterLanguage) throw new EpmsProblemException(422, "master_language");
        if (await Store.GetVariantAsync(versionId, lang, ct) is not null) throw new ConflictException("translation_exists");
        await services.GetRequiredService<IContentCommands>().CreateVariantAsync(versionId, lang, VariantStart.Skeleton, null, ct);
        var tr = (await SyncAsync(c, ct)).First(t => t.Language == lang);
        await uow.ExecuteAsync(_ =>
        {
            outbox.Publish(new TranslationStarted(c.D.Id, c.V.Id, lang, tr.Id));
            outbox.Publish(new ClausesFlagged(c.D.Id, c.V.Id, lang, [.. tr.Clauses.Select(x => x.StableKey)]));
            audit.Record("loc.translation.started", "lib.document", c.D.Code, null, new { version = c.Label, language = lang, clauses = tr.Clauses.Count });
            return Task.CompletedTask;
        }, ct);
        return await BuildGridAsync(c, tr, true, false, ct);
    }

    private async Task<(Ctx C, Translation T)> ForTranslationAsync(Guid translationId, CancellationToken ct)
    {
        var versionId = await db.Translations.AsNoTracking().Where(t => t.Id == translationId).Select(t => (Guid?)t.VersionId).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("translation_not_found");
        var c = await RequireEditAsync(versionId, ct);
        var tr = (await SyncAsync(c, ct)).First(t => t.Id == translationId);
        return (c, tr);
    }

    private static void CheckEtag(Translation t, string? ifMatch)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return;
        var tags = ifMatch.Split(',').Select(x => x.Trim().Replace("W/", "", StringComparison.Ordinal));
        if (!tags.Contains(ETags.For(t.Version)) && !tags.Contains("*")) throw new PreconditionFailedException();
    }

    /// <summary>Writes one clause of the translation (the grid's inline editor). Edits never create flags (M06 §5 rule 4).</summary>
    internal async Task<TranslationGrid> SetTextAsync(Guid translationId, string key, string? text, CancellationToken ct) =>
        await SetTextAsync(translationId, key, text, null, ct);

    /// <summary>Saves a translated clause: plain <paramref name="text"/>, or inline rich <paramref name="inline"/> content that keeps
    /// bold, italic, underline, superscript, links and footnotes (G-M06-2).</summary>
    internal async Task<TranslationGrid> SetTextAsync(Guid translationId, string key, string? text, JsonArray? inline, CancellationToken ct)
    {
        var (c, tr) = await ForTranslationAsync(translationId, ct);
        if (tr.Clauses.All(x => x.StableKey != key)) throw new NotFoundException("clause_not_found");
        JsonArray content;
        if (inline is not null)
        {
            content = InlineContent.Sanitize(inline);
            if (InlineContent.Plain(content).Length > 20_000) throw new ValidationFailedException(new Dictionary<string, string[]> { ["text"] = ["max 20000"] });
        }
        else
        {
            var value = (text ?? "").Trim();
            if (value.Length > 20_000) throw new ValidationFailedException(new Dictionary<string, string[]> { ["text"] = ["max 20000"] });
            content = value.Length == 0 ? new JsonArray() : new JsonArray(new JsonObject { ["type"] = "text", ["text"] = value });
        }
        await services.GetRequiredService<IClauseEditor>().UpsertClauseAsync(c.V.Id, tr.Language, key, content, Me, ct);
        return await BuildGridAsync(c, tr, true, false, ct);
    }

    internal Task<TranslationGrid> MarkUpdatedAsync(Guid translationId, string key, string? ifMatch, CancellationToken ct) =>
        ResolveAsync(translationId, key, ifMatch, Resolutions.Updated, ct);

    internal Task<TranslationGrid> ConfirmAsync(Guid translationId, string key, string? ifMatch, CancellationToken ct) =>
        ResolveAsync(translationId, key, ifMatch, Resolutions.Confirmed, ct);

    private async Task<TranslationGrid> ResolveAsync(Guid translationId, string key, string? ifMatch, string resolution, CancellationToken ct)
    {
        var (c, snapshot) = await ForTranslationAsync(translationId, ct);
        CheckEtag(snapshot, ifMatch);
        var masterText = (await MasterAsync(c.V.Id, c.D.MasterLanguage, ct)).FirstOrDefault(m => m.Key == key)?.Text;
        var text = (await TextsAsync(c.V.Id, snapshot.Language, ct)).GetValueOrDefault(key);
        var tr = await MutateAsync(c, translationId, row =>
        {
            var s = row.Clauses.FirstOrDefault(x => x.StableKey == key) ?? throw new NotFoundException("clause_not_found");
            if (s.State == SyncStates.Current) throw new ConflictException("clause_not_flagged");
            if (resolution == Resolutions.Updated)
            {
                if (ClauseHash.IsEmpty(text) || s.TranslationHashAtFlag == ClauseHash.Of(text)) throw new EpmsProblemException(422, "no_change_since_flag");
            }
            else if (s.State == SyncStates.Untranslated) throw new EpmsProblemException(422, "clause_untranslated");
            else if (s.State == SyncStates.AiPending) throw new EpmsProblemException(422, "ai_pending_review");
            if (s.MasterChange == MasterChanges.Removed)
            {
                // "Keep": the translation keeps a clause the master no longer has, with a warning; the row stays until the master changes.
                s.State = SyncStates.Current;
                s.Resolution = resolution; s.ResolvedBy = Me; s.ResolvedAt = clock.UtcNow; s.TranslationHashAtFlag = null;
            }
            else MasterSync.Resolve(s, masterText ?? "", resolution, Me, clock.UtcNow);
            audit.Record(resolution == Resolutions.Updated ? "loc.clause.updated" : "loc.clause.confirmed", "lib.document", c.D.Code, null,
                new { version = c.Label, language = row.Language, key });
            outbox.Publish(new ClauseResolved(c.D.Id, c.V.Id, row.Language, key, resolution));
        }, ct);
        return await BuildGridAsync(c, tr, true, false, ct);
    }

    /// <summary>"Remove from translation" for a clause the master deleted.</summary>
    internal async Task<TranslationGrid> RemoveAsync(Guid translationId, string key, string? ifMatch, CancellationToken ct)
    {
        var (c, snapshot) = await ForTranslationAsync(translationId, ct);
        CheckEtag(snapshot, ifMatch);
        var s0 = snapshot.Clauses.FirstOrDefault(x => x.StableKey == key) ?? throw new NotFoundException("clause_not_found");
        if (s0.MasterChange != MasterChanges.Removed) throw new EpmsProblemException(422, "clause_not_removed");
        await services.GetRequiredService<IClauseEditor>().RemoveClauseAsync(c.V.Id, snapshot.Language, key, Me, ct);
        var tr = await MutateAsync(c, translationId, row =>
        {
            var s = row.Clauses.FirstOrDefault(x => x.StableKey == key);
            if (s is not null) row.Clauses.Remove(s);
            audit.Record("loc.clause.removed", "lib.document", c.D.Code, null, new { version = c.Label, language = row.Language, key });
            outbox.Publish(new ClauseResolved(c.D.Id, c.V.Id, row.Language, key, "removed"));
        }, ct);
        return await BuildGridAsync(c, tr, true, false, ct);
    }

    /// <summary>BR-19: "current" only when no clause is flagged; 409 flags_outstanding lists them.</summary>
    internal async Task<TranslationGrid> MarkCurrentAsync(Guid translationId, string? ifMatch, CancellationToken ct)
    {
        var (c, snapshot) = await ForTranslationAsync(translationId, ct);
        CheckEtag(snapshot, ifMatch);
        var tr = await MutateAsync(c, translationId, row =>
        {
            var open = row.Clauses.Where(x => x.Flagged).OrderBy(x => x.StableKey, StringComparer.Ordinal).ToList();
            if (open.Count > 0)
                throw new EpmsProblemException(409, "flags_outstanding", open.ToDictionary(x => x.StableKey, x => new[] { x.State }));
            row.MarkedCurrentBy = Me;
            row.MarkedCurrentAt = clock.UtcNow;
            audit.Record("loc.translation.marked_current", "lib.document", c.D.Code, null, new { version = c.Label, language = row.Language });
            outbox.Publish(new TranslationMarkedCurrent(c.D.Id, c.V.Id, row.Language, Me));
        }, ct);
        return await BuildGridAsync(c, tr, true, false, ct);
    }

    /// <summary>AI translation (M22): the suggestion is written as an AI-marked clause and stays not current until a human accepts it.</summary>
    public async Task ApplyAiSuggestionAsync(Guid translationId, string clauseKey, string text, string aiInteractionId, CancellationToken ct)
    {
        await services.GetRequiredService<Epms.Kernel.Flags.IFeatureFlags>().RequireAsync(LocFlags.AiTranslate, ct);
        var (c, _) = await ForTranslationAsync(translationId, ct);
        await SetTextAsync(translationId, clauseKey, text, ct);
        await MutateAsync(c, translationId, row =>
        {
            var s = row.Clauses.FirstOrDefault(x => x.StableKey == clauseKey) ?? throw new NotFoundException("clause_not_found");
            s.State = SyncStates.AiPending;
            s.AiInteractionId = aiInteractionId;
        }, ct);
    }

    private async Task<Translation> MutateAsync(Ctx c, Guid translationId, Action<Translation> change, CancellationToken ct)
    {
        string before = "", after = "";
        var tr = await uow.ExecuteAsync(async t =>
        {
            var row = await db.Translations.Include(x => x.Clauses).FirstAsync(x => x.Id == translationId, t);
            before = row.Status;
            change(row);
            row.Status = StatusCalc.Compute(row.Clauses.Select(s => s.State), row.MarkedCurrentAt is not null);
            if (row.Status != TranslationStatuses.Current && row.Clauses.Any(s => s.Flagged)) { row.MarkedCurrentAt = null; row.MarkedCurrentBy = null; }
            row.Version++;
            after = row.Status;
            if (before != after) outbox.Publish(new TranslationStatusChanged(c.D.Id, c.V.Id, row.Language, row.Status));
            return row;
        }, ct);
        if (before != after) await PushDocumentStatusAsync(c.D, ct);
        return tr;
    }
}
