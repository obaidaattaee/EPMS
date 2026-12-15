using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Flags;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Authoring.Domain;
using Epms.Modules.Authoring.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Epms.Modules.Authoring.Application;

/// <summary>The editor: read a draft, save it (collaboration store hook or PUT fallback), collab tokens, AI decisions, co-authors.</summary>
internal sealed class ContentService(AutDbContext db, IUnitOfWork uow, AutAccess access, IDocumentCatalogue docs, IVersionQueries versions,
    IVersionCommands versionCommands, IUserDirectory users, IAuditWriter audit, IOutbox outbox, IClock clock, IFeatureFlags flags, IFileService files,
    ITenantContext tenant, IOptions<AutOptions> options, SettingsService settings, IServiceProvider services) : IClauseEditor, ISubmitReadiness
{
    private readonly AutOptions _o = options.Value;
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    // ── Read ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The editor for a document code: its open draft (or latest version) in the requested or master language.</summary>
    public async Task<EditorView> EditorAsync(string code, string? lang, CancellationToken ct)
    {
        var d = await docs.GetByCodeAsync(code, ct) ?? throw new NotFoundException("document_not_found");
        var v = await versions.GetDraftAsync(d.Id, ct) ?? (await versions.ListAsync(d.Id, ct)).FirstOrDefault();
        d = await access.ViewableAsync(d.Id, v, ct);
        if (v is null) throw new NotFoundException("no_draft");
        return await ViewAsync(d, v, lang, ct);
    }

    public async Task<EditorView> VariantAsync(Guid versionId, string lang, CancellationToken ct)
    {
        var v = await versions.GetAsync(versionId, ct) ?? throw new NotFoundException();
        var d = await access.ViewableAsync(v.DocumentId, v, ct);
        return await ViewAsync(d, v, lang, ct);
    }

    internal async Task<EditorView> ViewAsync(DocumentInfo d, DocumentVersionInfo v, string? lang, CancellationToken ct)
    {
        var variant = await db.Variants.AsNoTracking().FirstOrDefaultAsync(x => x.VersionId == v.Id && x.Language == (lang ?? d.MasterLanguage), ct)
            ?? await db.Variants.AsNoTracking().FirstOrDefaultAsync(x => x.VersionId == v.Id && x.IsMaster, ct)
            ?? throw new NotFoundException("no_variant");
        Guid[] ids = [d.OwnerId, v.AuthorId, .. v.CoAuthorIds, .. variant.SavedBy is { } s ? new[] { s } : []];
        var people = (await users.GetManyAsync(ids.Distinct().ToList(), ct)).ToDictionary(u => u.Id);
        PersonRef? P(Guid? id) => id is { } x && people.TryGetValue(x, out var u) ? new PersonRef(u.Id, u.NameEn, u.NameAr, u.Initials, u.AvatarColor) : null;
        var canEdit = access.CanEdit(d, v);
        var reason = canEdit ? null
            : !v.IsDraft ? "in_review"
            : d.Status is DocumentStatuses.Retired or DocumentStatuses.Archived ? "retired"
            : "no_permission";
        var content = JsonNode.Parse(variant.ContentJson)!.AsObject();
        SourceFileView? source = null;
        if (variant.SourceFileId is { } sf && await files.GetAsync(sf, ct) is { } f)
            source = new SourceFileView(f.Id, f.Name, f.ContentType, f.Size, f.Status, await SourceFiles.PreviewUrlAsync(files, f, variant.SourcePreviewFileId, ct),
                f.Name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase));
        var cfg = await settings.CurrentAsync(ct);
        return new EditorView(
            new EditorDocument(d.Id, d.Code, d.TypeCode, d.TitleEn, d.TitleAr, d.Status, d.Classification, d.MasterLanguage, P(d.OwnerId), d.DepartmentCode,
                d.CategoryId, d.ReviewFrequencyMonths, d.EffectiveDate, d.FrameworkIds, d.Custom, d.CurrentVersionLabel, d.Version, d.Languages),
            new EditorVersion(v.Id, v.DisplayLabel, v.Status, v.BasedOnLabel, P(v.AuthorId), v.CoAuthorIds.Select(x => P(x)).OfType<PersonRef>().ToList(),
                v.Editors, v.LastSavedAt),
            new EditorVariant(variant.Id, variant.Language, variant.IsMaster, content, variant.SourceMode, source, variant.WordCount, variant.ClauseCount,
                variant.SavedAt, P(variant.SavedBy), variant.Etag, variant.CollabEpoch),
            await ClausesAsync(variant.Id, ct), canEdit, access.CanManage(d), reason,
            new Dictionary<string, bool> { [AutFlags.Suggestions] = await flags.IsEnabledAsync(AutFlags.Suggestions, ct) },
            _o.CollabUrl, CollabDocumentName(variant.Id), [.. Checks(d, content), .. await ExtraChecksAsync(v.Id, ct)], cfg.MaxAttachmentMb, cfg.AllowDocxConvert,
            await access.CanCommentAsync(d, v, ct), await ClauseChangesAsync(variant.Id, ct));
    }

    /// <summary>Clauses changed in this version, with who changed them last and when (G-M05-2).</summary>
    internal async Task<IReadOnlyList<ClauseChangeInfo>> ClauseChangesAsync(Guid variantId, CancellationToken ct)
    {
        var rows = await db.Clauses.AsNoTracking().Where(c => c.VariantId == variantId && c.ChangedAt != null && c.ChangedBy != null)
            .OrderBy(c => c.Order).Select(c => new { c.StableKey, c.ChangedBy, c.ChangedAt }).ToListAsync(ct);
        if (rows.Count == 0) return [];
        var people = (await users.GetManyAsync(rows.Select(r => r.ChangedBy!.Value).Distinct().ToList(), ct)).ToDictionary(u => u.Id);
        return rows.Select(r => new ClauseChangeInfo(r.StableKey,
            people.TryGetValue(r.ChangedBy!.Value, out var u) ? new PersonRef(u.Id, u.NameEn, u.NameAr, u.Initials, u.AvatarColor) : null, r.ChangedAt!.Value)).ToList();
    }

    internal async Task<IReadOnlyList<ClauseInfo>> ClausesAsync(Guid variantId, CancellationToken ct) =>
        await db.Clauses.AsNoTracking().Where(c => c.VariantId == variantId).OrderBy(c => c.Order)
            .Select(c => new ClauseInfo(c.StableKey, c.Number, c.IsHeading, c.SectionKey, c.TextPlain, c.Html, c.AiSuggested)).ToListAsync(ct);

    /// <summary>Pre-submit checks (editor slot "submitChecks"): M08 blocks submit while any is false (BR-20).</summary>
    internal static IReadOnlyList<SubmitCheck> Checks(DocumentInfo d, JsonObject content)
    {
        var empty = ContentModel.EmptyMandatorySections(content);
        return
        [
            new("metadata", !string.IsNullOrWhiteSpace(d.MasterLanguage == "ar" ? d.TitleAr : d.TitleEn) && d.CategoryId != Guid.Empty),
            new("ai_resolved", !ContentModel.HasUnresolvedAiSuggestions(content)),
            // AUT-03 / FS-M04-1: every mandatory template section needs content; each empty one is its own blocker ("section_empty:scope").
            .. empty.Count == 0 ? [new SubmitCheck("mandatory_sections", true)] : empty.Select(k => new SubmitCheck($"section_empty:{k}", false)),
        ];
    }

    public async Task<IReadOnlyList<SubmitCheck>> SubmitChecksAsync(Guid versionId, CancellationToken ct)
    {
        var v = await versions.GetAsync(versionId, ct) ?? throw new NotFoundException();
        var d = await access.ViewableAsync(v.DocumentId, v, ct);
        var variant = await db.Variants.AsNoTracking().FirstOrDefaultAsync(x => x.VersionId == v.Id && x.IsMaster, ct) ?? throw new NotFoundException("no_variant");
        return [.. Checks(d, JsonNode.Parse(variant.ContentJson)!.AsObject()), .. await ExtraChecksAsync(v.Id, ct)];
    }

    /// <summary>The same checks without the viewer rule (M08 submission gate, which checks submit rights itself).</summary>
    public async Task<IReadOnlyList<SubmitCheck>> ChecksAsync(Guid versionId, CancellationToken ct)
    {
        var v = await versions.GetAsync(versionId, ct) ?? throw new NotFoundException("version_not_found");
        var d = await docs.GetAsync(v.DocumentId, ct) ?? throw new NotFoundException("document_not_found");
        var variant = await db.Variants.AsNoTracking().FirstOrDefaultAsync(x => x.VersionId == v.Id && x.IsMaster, ct) ?? throw new NotFoundException("no_variant");
        return [.. Checks(d, JsonNode.Parse(variant.ContentJson)!.AsObject()), .. await ExtraChecksAsync(v.Id, ct)];
    }

    /// <summary>Checks other modules contribute (M06 translation). Resolved lazily: those modules depend on Authoring.</summary>
    private async Task<IReadOnlyList<SubmitCheck>> ExtraChecksAsync(Guid versionId, CancellationToken ct)
    {
        var list = new List<SubmitCheck>();
        foreach (var p in services.GetServices<ISubmitCheckProvider>()) list.AddRange(await p.GetChecksAsync(versionId, ct));
        return list;
    }

    // ── Clause-level edits (M06 translation grid) ──────────────────────────────────────────────────────────────

    public Task<VariantInfo> UpsertClauseAsync(Guid versionId, string lang, string stableKey, JsonArray content, Guid editor, CancellationToken ct) =>
        EditClauseAsync(versionId, lang, editor, (json, master) =>
        {
            if (!ContentModel.UpsertInline(json, master, stableKey, content, lang)) throw new NotFoundException("clause_not_found");
        }, ct);

    public Task<VariantInfo> RemoveClauseAsync(Guid versionId, string lang, string stableKey, Guid editor, CancellationToken ct) =>
        EditClauseAsync(versionId, lang, editor, (json, _) =>
        {
            if (!ContentModel.RemoveKey(json, stableKey)) throw new NotFoundException("clause_not_found");
        }, ct);

    private async Task<VariantInfo> EditClauseAsync(Guid versionId, string lang, Guid editor, Action<JsonObject, JsonObject> change, CancellationToken ct)
    {
        var v = await versions.GetAsync(versionId, ct) ?? throw new NotFoundException("version_not_found");
        if (!v.IsDraft) throw new EpmsProblemException(409, "version_locked");
        var d = await docs.GetAsync(v.DocumentId, ct) ?? throw new NotFoundException("document_not_found");
        return await uow.ExecuteAsync(async c =>
        {
            var variant = await db.Variants.FirstOrDefaultAsync(x => x.VersionId == v.Id && x.Language == lang, c) ?? throw new NotFoundException("no_variant");
            var master = await db.Variants.AsNoTracking().FirstAsync(x => x.VersionId == v.Id && x.IsMaster, c);
            var json = JsonNode.Parse(variant.ContentJson)!.AsObject();
            change(json, JsonNode.Parse(master.ContentJson)!.AsObject());
            variant.YdocState = null; // the JSON is now the source of truth; an open collaborative editor reloads (new epoch)
            variant.CollabEpoch++;
            await ApplySaveAsync(d, v, variant, json, Projection.Hash(json), [editor], c);
            return ContentStore.Info(variant);
        }, ct);
    }

    // ── Save ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Non-collab save fallback (If-Match). Duplicate keys, removed mandatory sections and edited locked headings are refused with 422.</summary>
    public async Task<EditorView> SaveAsync(Guid versionId, string lang, SaveContentRequest r, string? ifMatch, CancellationToken ct)
    {
        var v = await versions.GetAsync(versionId, ct) ?? throw new NotFoundException();
        var d = await access.EditableAsync(v.DocumentId, v, ct);
        var json = ParseDoc(r.Content);
        if (ContentModel.DuplicateKeys(json) is { Count: > 0 } dup) throw new EpmsProblemException(422, "duplicate_clause_key", detail: string.Join(", ", dup));
        await uow.ExecuteAsync(async c =>
        {
            var variant = await db.Variants.FirstOrDefaultAsync(x => x.VersionId == v.Id && x.Language == lang, c) ?? throw new NotFoundException("no_variant");
            Preconditions.Check(ifMatch, variant.Etag);
            var before = JsonNode.Parse(variant.ContentJson)!.AsObject();
            if (ContentModel.DuplicateSectionKeys(json) is { Count: > 0 } dupSections)
                throw new EpmsProblemException(422, "duplicate_section_key", detail: string.Join(", ", dupSections));
            // Locked sections are judged against the stored structure, so dropping or flipping "mandatory"/"key" doesn't unlock them.
            var locked = ContentModel.LockedSectionViolations(before, json);
            if (ContentModel.RemovedMandatorySections(before, json).Count > 0 || locked.Any(v => v.Problem == "removed"))
                throw new EpmsProblemException(422, "mandatory_section_removed");
            if (locked.FirstOrDefault(v => v.Problem == "unlocked") is { Key: not null } u)
                throw new EpmsProblemException(422, "mandatory_section_changed", detail: u.Key);
            if (locked.Where(v => v.Problem == "heading").Select(v => v.Key).ToList() is { Count: > 0 } headings)
                throw new EpmsProblemException(422, "mandatory_heading_changed", detail: string.Join(", ", headings));
            variant.YdocState = null; // the JSON is now the source of truth; the collaboration server rebuilds its state from it
            variant.CollabEpoch++;
            await ApplySaveAsync(d, v, variant, json, Projection.Hash(json), [access.Me], c);
        }, ct);
        return await ViewAsync(d, (await versions.GetAsync(v.Id, ct))!, lang, ct);
    }

    /// <summary>
    /// The collaboration server's store hook, idempotent by content hash (SDC-07): the Yjs state plus the ProseMirror JSON derived from
    /// it. Editors are the users whose tokens the collaboration server accepted for this document since the last store.
    /// </summary>
    public async Task<bool> SaveStateAsync(Guid variantId, StateSaveRequest r, CancellationToken ct)
    {
        var json = ParseDoc(r.Content);
        var state = string.IsNullOrEmpty(r.State) ? null : Convert.FromBase64String(r.State);
        var hash = Projection.Hash(json);
        return await uow.ExecuteAsync(async c =>
        {
            var variant = await db.Variants.FirstOrDefaultAsync(x => x.Id == variantId, c) ?? throw new NotFoundException("no_variant");
            if (r.Initial)
            {
                // The collaboration server built its first state from the JSON: keep it so every later load shares one Yjs history.
                if (variant.YdocState is null && state is not null) variant.YdocState = state;
                return false;
            }
            if (variant.ContentHash == hash) { if (state is not null) variant.YdocState = state; return false; } // replay: no new projection
            var v = await versions.GetAsync(variant.VersionId, c) ?? throw new NotFoundException();
            if (!v.IsDraft) throw new EpmsProblemException(409, "version_locked");
            var d = await docs.GetAsync(variant.DocumentId, c) ?? throw new NotFoundException();
            variant.YdocState = state;
            await ApplySaveAsync(d, v, variant, json, hash, r.Editors ?? [], c);
            return true;
        }, ct);
    }

    public async Task<StateLoad> LoadStateAsync(Guid variantId, CancellationToken ct)
    {
        var variant = await db.Variants.AsNoTracking().FirstOrDefaultAsync(x => x.Id == variantId, ct) ?? throw new NotFoundException("no_variant");
        var v = await versions.GetAsync(variant.VersionId, ct);
        return new StateLoad(variant.YdocState is { } s ? Convert.ToBase64String(s) : null, JsonNode.Parse(variant.ContentJson)!.AsObject(), v?.IsDraft ?? false);
    }

    private async Task ApplySaveAsync(DocumentInfo d, DocumentVersionInfo v, ContentVariant variant, JsonObject json, string hash,
        IReadOnlyCollection<Guid> editors, CancellationToken ct)
    {
        var now = clock.UtcNow;
        variant.ContentJson = json.ToJsonString();
        variant.ContentHash = hash;
        variant.SavedAt = now;
        if (editors.LastOrDefault() is var last && last != Guid.Empty) variant.SavedBy = last;
        variant.Etag++;
        var change = await Projection.ApplyAsync(db, variant, json, ct, editors.LastOrDefault() is var who && who != Guid.Empty ? who : null, now);
        if (change.Any) outbox.Publish(new ClauseStructureChanged(v.Id, variant.Id, change.Added, change.Removed, change.Reordered));
        var added = editors.Count > 0 ? await versionCommands.RecordEditorsAsync(v.Id, editors, now, ct) : [];
        // Autosaves aren't audited one by one: only each user's first edit of a draft (M04 §9 audit).
        foreach (var u in added) audit.Record("aut.content.first_edit", "lib.document", d.Code, after: new { user = u, version = v.ProvisionalLabel });
        if (variant.EventAt is null || now - variant.EventAt >= TimeSpan.FromMinutes(1))
        {
            variant.EventAt = now; // Aut.ContentSaved at most once a minute per variant
            outbox.Publish(new ContentSaved(d.Id, v.Id, variant.Id, variant.Language, [.. v.Editors.Union(editors)]));
        }
    }

    private static JsonObject ParseDoc(JsonElement e)
    {
        var node = e.ValueKind == JsonValueKind.Object ? JsonNode.Parse(e.GetRawText()) as JsonObject : null;
        if (node is null || (string?)node["type"] != "doc") throw new ValidationFailedException(new Dictionary<string, string[]> { ["content"] = ["invalid"] });
        if (Encoding.UTF8.GetByteCount(node.ToJsonString()) > 8 * 1024 * 1024)
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["content"] = ["too_large"] });
        return node;
    }

    // ── Collaboration ───────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The collaboration server's document name: "{tenant}:{variantId}" (the token is bound to it).</summary>
    private string CollabDocumentName(Guid variantId) => $"{tenant.Tenant!.Slug}:{variantId}";

    /// <summary>A short-lived token for the collaboration server; only users who may edit get one (M04-US-07).</summary>
    public async Task<CollabToken> CollabTokenAsync(Guid variantId, CancellationToken ct)
    {
        var variant = await db.Variants.AsNoTracking().FirstOrDefaultAsync(x => x.Id == variantId, ct) ?? throw new NotFoundException("no_variant");
        var v = await versions.GetAsync(variant.VersionId, ct) ?? throw new NotFoundException();
        await access.EditableAsync(variant.DocumentId, v, ct);
        var me = await users.GetAsync(access.Me, ct);
        var exp = clock.UtcNow.AddMinutes(_o.CollabTokenMinutes);
        var name = CollabDocumentName(variant.Id);
        var color = me?.AvatarColor ?? "#0f766e";
        var payload = JsonSerializer.Serialize(new
        {
            doc = name, tenant = tenant.Tenant!.Slug, variant = variant.Id, user = access.Me, nameEn = me?.NameEn, nameAr = me?.NameAr, initials = me?.Initials,
            color, exp = exp.ToUnixTimeSeconds(),
        }, Web);
        return new CollabToken(CollabTokens.Sign(payload, _o.CollabSecret), name, _o.CollabUrl, exp, color);
    }

    // ── Images ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A fresh signed link for an image in the content (signed links expire, so content stores the file id). Allowed for the uploader
    /// (the image may not be saved yet) or for anyone who can view a version whose content contains it.
    /// </summary>
    public async Task<ImageUrl> ImageUrlAsync(Guid fileId, CancellationToken ct)
    {
        var own = await files.GetOwnUploadAsync(fileId, ct);
        var f = own ?? await files.GetAsync(fileId, ct);
        if (f is null || f.OwnerModule != "aut" || f.DownloadUrl is null) throw new NotFoundException();
        if (own is null)
        {
            var needle = $"%{fileId}%";
            var holders = await db.Variants.FromSqlInterpolated($"SELECT * FROM aut.content_variant WHERE content_json::text LIKE {needle}")
                .AsNoTracking().Select(v => new { v.DocumentId, v.VersionId }).Take(20).ToListAsync(ct);
            var visible = false;
            foreach (var h in holders)
            {
                if (await docs.GetAsync(h.DocumentId, ct) is { } d && await access.CanViewAsync(d, await versions.GetAsync(h.VersionId, ct), ct)) { visible = true; break; }
            }
            if (!visible) throw new NotFoundException();
        }
        return new ImageUrl(f.DownloadUrl, f.DownloadExpiresAt);
    }

    // ── AI suggestions (BR-20) and co-authors ───────────────────────────────────────────────────────────────────

    /// <summary>Records who accepted or rejected an AI-suggested clause and when (the editor removes the mark or the clause).</summary>
    public async Task AiDecisionAsync(Guid versionId, AiDecisionRequest r, CancellationToken ct)
    {
        var v = await versions.GetAsync(versionId, ct) ?? throw new NotFoundException();
        var d = await access.EditableAsync(v.DocumentId, v, ct);
        if (r.Decision is not ("accepted" or "rejected") || string.IsNullOrWhiteSpace(r.StableKey))
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["decision"] = ["invalid"] });
        var variantIds = await db.Variants.AsNoTracking().Where(x => x.VersionId == v.Id).Select(x => x.Id).ToListAsync(ct);
        if (!await db.Clauses.AsNoTracking().AnyAsync(c => variantIds.Contains(c.VariantId) && c.StableKey == r.StableKey, ct))
            throw new NotFoundException("clause_not_found");
        await uow.ExecuteAsync(_ =>
        {
            audit.Record($"aut.ai_suggestion.{r.Decision}", "lib.document", d.Code,
                after: new { clause = r.StableKey, interaction = r.InteractionId, by = access.Me, at = clock.UtcNow, version = v.ProvisionalLabel });
            return Task.CompletedTask;
        }, ct);
    }

    public async Task<EditorView> SetCoAuthorsAsync(Guid versionId, CoAuthorsRequest r, CancellationToken ct)
    {
        var v = await versions.GetAsync(versionId, ct) ?? throw new NotFoundException();
        var d = await access.ViewableAsync(v.DocumentId, v, ct);
        if (!access.CanManage(d)) throw new EpmsProblemException(403, "forbidden");
        var ids = (r.UserIds ?? []).Distinct().ToList();
        var known = await users.GetManyAsync(ids, ct);
        if (known.Count != ids.Count || known.Any(u => u.Status != "active"))
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["userIds"] = ["unknown"] });
        await uow.ExecuteAsync(async c =>
        {
            await versionCommands.SetCoAuthorsAsync(v.Id, ids, c);
            audit.Record("aut.coauthors.changed", "lib.document", d.Code, after: new { users = ids });
        }, ct);
        return await ViewAsync(d, (await versions.GetAsync(v.Id, ct))!, null, ct);
    }
}

/// <summary>Compact HMAC-SHA256 tokens: base64url(payload) "." base64url(signature). Verified by apps/collab with the same secret.</summary>
internal static class CollabTokens
{
    public static string Sign(string payloadJson, string base64Secret)
    {
        var body = B64(Encoding.UTF8.GetBytes(payloadJson));
        return $"{body}.{B64(HMACSHA256.HashData(Key(base64Secret), Encoding.ASCII.GetBytes(body)))}";
    }

    /// <summary>The payload JSON when the signature is valid and the token hasn't expired; null otherwise.</summary>
    public static string? Verify(string token, string base64Secret, DateTimeOffset now)
    {
        var parts = token.Split('.');
        if (parts.Length != 2) return null;
        var expected = B64(HMACSHA256.HashData(Key(base64Secret), Encoding.ASCII.GetBytes(parts[0])));
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(parts[1]))) return null;
        var json = Encoding.UTF8.GetString(Convert.FromBase64String(Pad(parts[0].Replace('-', '+').Replace('_', '/'))));
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("exp").GetInt64() < now.ToUnixTimeSeconds() ? null : json;
    }

    private static byte[] Key(string base64Secret) => string.IsNullOrEmpty(base64Secret)
        ? throw new InvalidOperationException("Epms:Aut:CollabSecret is not configured.")
        : Convert.FromBase64String(base64Secret);

    private static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static string Pad(string s) => s + new string('=', (4 - s.Length % 4) % 4);
}
