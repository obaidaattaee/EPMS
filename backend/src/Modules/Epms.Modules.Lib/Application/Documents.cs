using System.Text.Json;
using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Lib.Domain;
using Epms.Modules.Lib.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Epms.Modules.Lib.Application;

// ── DTOs ───────────────────────────────────────────────────────────────────────────────────────────────────────────

public sealed record PersonRef(Guid Id, string NameEn, string? NameAr, string Initials, string AvatarColor, bool Active);
public sealed record CategoryRef(Guid Id, string Key, string NameEn, string NameAr, string Icon, string Tone);

public sealed record DocumentListItem(Guid Id, string Code, string TypeCode, string? TitleEn, string? TitleAr, string? SummaryEn, string? SummaryAr,
    CategoryRef? Category, PersonRef? Owner, string DepartmentCode, string Classification, string Status, string? VersionLabel,
    DateOnly? EffectiveDate, DateOnly? NextReviewDate, bool Overdue, string TranslationStatus, bool AttestationRequired, bool Favourite,
    IReadOnlyList<string> FrameworkIds, IReadOnlyList<string> Languages, bool CanEdit, bool CanDelete, bool MissingRequiredMetadata, long Version);

public sealed record DocumentLink(Guid Id, string Code, string TypeCode, string? TitleEn, string? TitleAr, string Status, CategoryRef? Category);
public sealed record RelatedDocument(Guid RelationId, string Kind, string Direction, string Label, DocumentLink Document, bool CanRemove);
public sealed record CustomFieldValue(string Key, string LabelEn, string LabelAr, string Type, JsonNode? Value, string? DisplayEn, string? DisplayAr, bool Required);
public sealed record AssignmentDto(IReadOnlyList<PersonRef> Users, IReadOnlyList<Guid> GroupIds);

public sealed record DocumentDetail(DocumentListItem Document, DocumentLink? Parent, IReadOnlyList<DocumentLink> Children,
    IReadOnlyList<RelatedDocument> Related, IReadOnlyList<CustomFieldValue> Custom, AssignmentDto? Assignment, long Views,
    int? ReviewFrequencyMonths, string MasterLanguage, IReadOnlyList<string> Tags, bool CanManageRelations, bool CanSetAssignment);

public sealed record DocumentQuery(
    string View = "documents", string? Scope = null, string? Q = null, string? Type = null, string? Category = null, string? Dept = null,
    string? Status = null, string? Cls = null, string? Framework = null, string? Control = null, string? Owner = null, string? Lang = null,
    string? Tag = null, DateOnly? EffectiveFrom = null, DateOnly? EffectiveTo = null, DateOnly? ReviewFrom = null, DateOnly? ReviewTo = null,
    bool? Overdue = null, string? Translation = null, string? Sort = null, bool? Favourites = null, string? Cursor = null, int? Limit = null);

public sealed record CreateDocumentRequest(string TypeCode, string? TitleEn, string? TitleAr, Guid? CategoryId, string? DepartmentCode, Guid? OwnerId,
    string? Classification, string? MasterLanguage, int? ReviewFrequencyMonths, List<string>? FrameworkIds, JsonObject? Custom, Guid? ParentId,
    string? SummaryEn, string? SummaryAr, List<string>? Tags, bool? AttestationRequired, List<Guid>? RestrictedUserIds, List<Guid>? RestrictedGroupIds);

public sealed record PatchDocumentRequest(string? TitleEn, string? TitleAr, string? SummaryEn, string? SummaryAr, Guid? CategoryId, string? DepartmentCode,
    Guid? OwnerId, string? Classification, int? ReviewFrequencyMonths, List<string>? FrameworkIds, List<string>? Tags, JsonObject? Custom,
    bool? AttestationRequired, List<string>? Languages, Guid? ParentId, bool? ClearParent, List<Guid>? RestrictedUserIds, List<Guid>? RestrictedGroupIds);

public sealed record AddRelationRequest(string Target, string Kind);
public sealed record AssignmentRequest(List<Guid>? UserIds, List<Guid>? GroupIds);

internal sealed record OffsetCursor(int O);

/// <summary>If-Match on writes (API-05): 428 when missing, 412 when stale.</summary>
internal static class Preconditions
{
    public static void Check(string? header, long currentVersion)
    {
        if (string.IsNullOrWhiteSpace(header)) throw new EpmsProblemException(428, "precondition_required");
        var tags = header.Split(',').Select(t => t.Trim().Replace("W/", "", StringComparison.Ordinal));
        if (!tags.Contains(ETags.For(currentVersion)) && !tags.Contains("*")) throw new PreconditionFailedException();
    }
}

/// <summary>Documents: lists, detail and commands (M03 §6). Visibility is part of every query (SDC-05, SDC-14).</summary>
internal sealed class DocumentService(LibDbContext db, IUnitOfWork uow, ViewerService viewers, IPermissionService permissions, IApplicabilityRule applicability,
    IUserDirectory users, ITaxonomy taxonomy, IDocumentTypeCatalogue types, IDocumentCodeGenerator codes, IMetadataSchema schema, IOrgDirectory org,
    IAuditWriter audit, IOutbox outbox, IClock clock, ICalendar calendar, LibIndexer indexer, IPublishedContentProvider content,
    Kernel.Events.IJobScheduler jobs, Kernel.Tenancy.ITenantContext tenant, Kernel.Tenancy.IPlanEntitlements entitlements)
    : IDocumentCatalogue, IDocumentCommands, IDocumentLifecycle
{
    private Dictionary<Guid, CategoryRef>? _categories;

    private Guid Me => viewers.CurrentUserId ?? throw new EpmsProblemException(401, "unauthenticated");
    private DateOnly Today => calendar.Today;

    private async Task<Dictionary<Guid, CategoryRef>> CategoriesAsync(CancellationToken ct) =>
        _categories ??= (await taxonomy.CategoriesAsync(ct)).ToDictionary(c => c.Id, c => new CategoryRef(c.Id, c.Key, c.NameEn, c.NameAr, c.Icon, c.Tone));

    private bool CanEdit(Document d) =>
        d.Status is not (DocumentStatuses.Retired or DocumentStatuses.Archived)
        && (permissions.HasAnyScope(LibPermissions.Edit, "all") || (permissions.HasAnyScope(LibPermissions.Edit, "own", "own_docs") && d.OwnerId == viewers.CurrentUserId));

    private bool CanDelete(Document d) =>
        DeleteRule.CanDelete(d.Status, d.EverApproved)
        && (permissions.Has(LibPermissions.ConfigDocuments) || (permissions.Has(LibPermissions.Edit) && (d.CreatedBy == viewers.CurrentUserId || d.OwnerId == viewers.CurrentUserId)));

    // ── Visibility-filtered sets ────────────────────────────────────────────────────────────────────────────────

    private async Task<DocRule> VisibleRuleAsync(CancellationToken ct) => VisibilityRule.For(await viewers.CurrentAsync(ct));

    private IQueryable<Document> Where(DocRule rule, string extraSql = "TRUE", List<NpgsqlParameter>? extra = null)
    {
        var p = new List<(string, string[])>();
        var sql = RuleCompiler.ToSql(rule, p);
        var parameters = p.Select(x => (object)new NpgsqlParameter(x.Item1, x.Item2)).Concat(extra ?? []).ToArray();
        // Both fragments are built from constants and named parameters only (RuleCompiler / FilteredAsync); values are never concatenated.
#pragma warning disable EF1002, EF1003
        return db.Documents.FromSqlRaw("SELECT d.* FROM lib.document d WHERE " + sql + " AND (" + extraSql + ")", parameters).AsNoTracking();
#pragma warning restore EF1002, EF1003
    }

    public async Task<IReadOnlyList<Document>> VisibleAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var rule = await VisibleRuleAsync(ct);
        return await Where(rule, "d.id = ANY(@ids)", [new NpgsqlParameter("ids", ids.ToArray())]).ToListAsync(ct);
    }

    // ── Lists ───────────────────────────────────────────────────────────────────────────────────────────────────

    private void RequireReader()
    {
        if (!permissions.Has(LibPermissions.ViewPublished) && !permissions.Has(LibPermissions.ViewDrafts)) throw new EpmsProblemException(403, "forbidden");
    }

    private static string[] Csv(string? v) => string.IsNullOrWhiteSpace(v) ? [] : v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The filtered, visible set for a query (without paging). <paramref name="ignoreStatus"/> drops the status filter (status tiles).</summary>
    private async Task<IQueryable<Document>> FilteredAsync(DocumentQuery q, bool ignoreStatus, CancellationToken ct)
    {
        var viewer = await viewers.CurrentAsync(ct);
        var rule = VisibilityRule.For(viewer);
        var library = q.View == "library";
        // External users only ever get what applies to them (M12 §7.4, D-M03): the scope toggle is hidden for them and "all" is ignored.
        if (viewer.IsExternal) q = q with { Scope = "mine" };
        if (q.Scope == "mine") rule = DocRule.All(rule, await applicability.BuildFilterAsync(viewer.UserId, ct));

        var where = new List<string>();
        var ps = new List<NpgsqlParameter>();
        void Add(string sql, string name, object value) { where.Add(sql); ps.Add(new NpgsqlParameter(name, value)); }

        var statuses = ignoreStatus ? [] : Csv(q.Status);
        if (library)
        {
            // Library: published documents; retired ones only with the Retired filter or under "All I can access" (BR-10).
            if (statuses.Length == 0) statuses = q.Scope == "mine" ? [DocumentStatuses.Published, DocumentStatuses.UnderRevision] : DocumentStatuses.PublishedSide;
            statuses = statuses.Intersect(DocumentStatuses.PublishedSide).ToArray();
            if (statuses.Length == 0) statuses = ["__none__"];
        }
        else if (!viewer.DraftScopes.Contains("all") && !viewer.DraftScopes.Contains("view") && viewer.DraftScopes.Count > 0)
        {
            // Workspace for own-scope authors: their own documents and their department's (M03-US-07).
            var unit = (await users.GetAsync(viewer.UserId, ct))?.OrgUnitCode ?? "";
            Add("(d.owner_id = @me OR d.department_code = @myunit)", "me", viewer.UserId);
            ps.Add(new NpgsqlParameter("myunit", unit));
        }
        if (statuses.Length > 0) Add("d.status = ANY(@st)", "st", statuses);
        if (!string.IsNullOrWhiteSpace(q.Q))
        {
            var text = q.Q.Trim();
            Add("(d.code ILIKE @q OR d.title_en ILIKE @q OR d.summary_en ILIKE @q OR " +
                "translate(regexp_replace(coalesce(d.title_ar,''), '[ً-ْـ]', '', 'g'), 'أإآٱىة', 'ااااايه') ILIKE @qa)",
                "q", $"%{text.Replace("%", "\\%").Replace("_", "\\_")}%");
            ps.Add(new NpgsqlParameter("qa", $"%{ArabicNormalizer.Normalize(text)}%"));
        }
        if (Csv(q.Type) is { Length: > 0 } t) Add("d.type_code = ANY(@ty)", "ty", t);
        if (Csv(q.Category) is { Length: > 0 } cat) Add("d.category_id::text = ANY(@cat)", "cat", cat);
        if (Csv(q.Dept) is { Length: > 0 } dept) Add("d.department_code = ANY(@dept)", "dept", dept);
        if (Csv(q.Cls) is { Length: > 0 } cls) Add("d.classification = ANY(@cls)", "cls", cls);
        if (Csv(q.Framework) is { Length: > 0 } fw) Add("d.framework_ids && @fw", "fw", fw);
        if (Csv(q.Control) is { Length: > 0 } ctl) Add("d.control_ids && @ctl", "ctl", ctl);
        if (Csv(q.Owner) is { Length: > 0 } own) Add("d.owner_id::text = ANY(@own)", "own", own);
        if (Csv(q.Lang) is { Length: > 0 } lang) Add("d.languages && @lang", "lang", lang);
        if (Csv(q.Tag) is { Length: > 0 } tag) Add("d.tags && @tag", "tag", tag);
        if (Csv(q.Translation) is { Length: > 0 } tr) Add("d.translation_status = ANY(@tr)", "tr", tr);
        if (q.EffectiveFrom is { } ef) Add("d.effective_date >= @ef", "ef", ef);
        if (q.EffectiveTo is { } et) Add("d.effective_date <= @et", "et", et);
        if (q.ReviewFrom is { } rf) Add("d.next_review_date >= @rf", "rf", rf);
        if (q.ReviewTo is { } rt) Add("d.next_review_date <= @rt", "rt", rt);
        if (q.Overdue == true) Add("(d.next_review_date < @today AND d.status IN ('published','under_revision'))", "today", Today);
        if (q.Favourites == true) Add("EXISTS (SELECT 1 FROM lib.favourite f WHERE f.document_id = d.id AND f.user_id = @fav)", "fav", viewer.UserId);
        return Where(rule, where.Count == 0 ? "TRUE" : string.Join(" AND ", where), ps);
    }

    public async Task<Page<DocumentListItem>> ListAsync(DocumentQuery q, CancellationToken ct)
    {
        RequireReader();
        var set = await FilteredAsync(q, false, ct);
        var total = await set.LongCountAsync(ct);
        var offset = Cursor.Decode<OffsetCursor>(q.Cursor)?.O ?? 0;
        var limit = Cursor.Limit(q.Limit);
        IOrderedQueryable<Document> ordered = q.Sort switch
        {
            "code" => set.OrderBy(d => d.Code),
            "effective" => set.OrderByDescending(d => d.EffectiveDate).ThenBy(d => d.Code),
            "review" => set.OrderBy(d => d.NextReviewDate).ThenBy(d => d.Code),
            "updated" => set.OrderByDescending(d => d.UpdatedAt).ThenBy(d => d.Code),
            _ => set.OrderBy(d => d.TitleEn ?? d.TitleAr).ThenBy(d => d.Code),
        };
        var rows = await ordered.Skip(offset).Take(limit).ToListAsync(ct);
        var items = await ToItemsAsync(rows, ct);
        return new Page<DocumentListItem>(items, offset + rows.Count < total ? Cursor.Encode(new OffsetCursor(offset + rows.Count)) : null, total);
    }

    public async Task<IReadOnlyDictionary<string, int>> StatusCountsAsync(DocumentQuery q, CancellationToken ct)
    {
        if (!permissions.Has(LibPermissions.ViewDrafts)) throw new EpmsProblemException(403, "forbidden");
        var set = await FilteredAsync(q with { View = "documents" }, true, ct);
        var counts = await set.GroupBy(d => d.Status).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        return DocumentStatuses.All.ToDictionary(s => s, s => counts.FirstOrDefault(c => c.Key == s)?.N ?? 0);
    }

    /// <summary>Category tile counts within the current scope and filters (excluding the category filter itself).</summary>
    public async Task<IReadOnlyDictionary<string, int>> CategoryCountsAsync(DocumentQuery q, CancellationToken ct)
    {
        RequireReader();
        var set = await FilteredAsync(q with { Category = null }, false, ct);
        var counts = await set.GroupBy(d => d.CategoryId).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        return counts.ToDictionary(c => c.Key.ToString(), c => c.N);
    }

    public async Task<IReadOnlyList<Guid>> VisibleOwnerIdsAsync(CancellationToken ct) =>
        await Where(await VisibleRuleAsync(ct)).Select(d => d.OwnerId).Distinct().ToListAsync(ct);

    /// <summary>List items for visible documents, keyed by id (favourites, recent, related widgets).</summary>
    public async Task<IReadOnlyDictionary<Guid, DocumentListItem>> ItemsForAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        (await ToItemsAsync(await VisibleAsync(ids, ct), ct)).ToDictionary(i => i.Id);

    private async Task<List<DocumentListItem>> ToItemsAsync(IReadOnlyList<Document> rows, CancellationToken ct)
    {
        var cats = await CategoriesAsync(ct);
        var people = await PeopleAsync(rows.Select(r => r.OwnerId), ct);
        var me = viewers.CurrentUserId;
        var ids = rows.Select(r => r.Id).ToArray();
        var favs = me is { } u ? (await db.Favourites.AsNoTracking().Where(f => f.UserId == u && ids.Contains(f.DocumentId)).Select(f => f.DocumentId).ToListAsync(ct)).ToHashSet() : [];
        var requiredByType = new Dictionary<string, IReadOnlyList<string>>();
        var list = new List<DocumentListItem>(rows.Count);
        foreach (var d in rows)
        {
            if (!requiredByType.TryGetValue(d.TypeCode, out var req))
                requiredByType[d.TypeCode] = req = (await schema.FieldsForAsync(d.TypeCode, ct)).Where(f => f.Required && f.Active).Select(f => f.Key).ToList();
            var custom = JsonNode.Parse(d.Custom) as JsonObject ?? [];
            var missing = req.Any(k => custom[k] is null || (custom[k] is JsonValue v && v.TryGetValue<string>(out var s) && string.IsNullOrWhiteSpace(s)));
            list.Add(Item(d, cats, people, favs.Contains(d.Id), missing));
        }
        return list;
    }

    private DocumentListItem Item(Document d, IReadOnlyDictionary<Guid, CategoryRef> cats, IReadOnlyDictionary<Guid, PersonRef> people, bool fav, bool missingRequired) =>
        new(d.Id, d.Code, d.TypeCode, d.TitleEn, d.TitleAr, d.SummaryEn, d.SummaryAr, cats.GetValueOrDefault(d.CategoryId), people.GetValueOrDefault(d.OwnerId),
            d.DepartmentCode, d.Classification, d.Status, d.CurrentVersionLabel, d.EffectiveDate, d.NextReviewDate,
            Domain.Overdue.Is(d.Status, d.NextReviewDate, Today), d.TranslationStatus, d.AttestationRequired, fav, d.FrameworkIds, d.Languages,
            CanEdit(d), CanDelete(d), missingRequired, d.Version);

    private async Task<Dictionary<Guid, PersonRef>> PeopleAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = await users.GetManyAsync(ids.Distinct().ToList(), ct);
        return list.ToDictionary(u => u.Id, u => new PersonRef(u.Id, u.NameEn, u.NameAr, u.Initials, u.AvatarColor, u.Status == "active"));
    }

    private static DocumentLink Link(Document d, IReadOnlyDictionary<Guid, CategoryRef> cats) =>
        new(d.Id, d.Code, d.TypeCode, d.TitleEn, d.TitleAr, d.Status, cats.GetValueOrDefault(d.CategoryId));

    // ── Detail ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Loads a visible document by id or code. Invisible and unknown documents are both 404 (never reveal a Restricted one).</summary>
    private async Task<Document> VisibleOrNotFoundAsync(string idOrCode, CancellationToken ct)
    {
        var rule = await VisibleRuleAsync(ct);
        var byId = Guid.TryParse(idOrCode, out var id);
        var d = byId
            ? await Where(rule, "d.id = @key", [new NpgsqlParameter("key", id)]).FirstOrDefaultAsync(ct)
            : await Where(rule, "d.code = @key", [new NpgsqlParameter("key", idOrCode.ToUpperInvariant())]).FirstOrDefaultAsync(ct);
        return d ?? throw new NotFoundException("document_not_found");
    }

    /// <summary>A Confidential or Restricted read is audited again only after this long (M12 §5, AUD-01).</summary>
    internal static readonly TimeSpan ReadAuditWindow = TimeSpan.FromMinutes(30);

    public async Task<DocumentDetail> DetailAsync(string idOrCode, CancellationToken ct)
    {
        RequireReader();
        var d = await VisibleOrNotFoundAsync(idOrCode, ct);
        var me = Me;
        var now = clock.UtcNow;
        await uow.ExecuteAsync(async c =>
        {
            // Confidential and Restricted reads are audited (AUD-01), once per person and document per 30 minutes (M12 §5): the last view
            // time is the recent-view row written just below. Internal/Public reads only count as views.
            if (Classifications.ReadAudited(d.Classification))
            {
                var last = await db.RecentViews.AsNoTracking().Where(r => r.UserId == me && r.DocumentId == d.Id).Select(r => (DateTimeOffset?)r.ViewedAt)
                    .FirstOrDefaultAsync(c);
                if (last is null || now - last.Value >= ReadAuditWindow)
                    audit.Record("doc.read", "lib.document", d.Code, after: new { classification = d.Classification, code = d.Code });
            }
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO lib.recent_view (tenant_id, user_id, document_id, viewed_at) VALUES (kernel.current_tenant(), @p0, @p1, @p2)
                ON CONFLICT (tenant_id, user_id, document_id) DO UPDATE SET viewed_at = EXCLUDED.viewed_at
                """, [me, d.Id, now], c);
            await db.Database.ExecuteSqlRawAsync("""
                DELETE FROM lib.recent_view WHERE user_id = @p0 AND document_id IN (
                    SELECT document_id FROM lib.recent_view WHERE user_id = @p0 ORDER BY viewed_at DESC OFFSET 50)
                """, [me], c);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO lib.document_view_stat (tenant_id, document_id, day, views) VALUES (kernel.current_tenant(), @p0, @p1, 1)
                ON CONFLICT (tenant_id, document_id, day) DO UPDATE SET views = lib.document_view_stat.views + 1
                """, [d.Id, Today], c);
        }, ct);

        var cats = await CategoriesAsync(ct);
        var item = (await ToItemsAsync([d], ct))[0];
        var parent = d.ParentDocumentId is { } pid ? (await VisibleAsync([pid], ct)).FirstOrDefault() : null;
        var rule = await VisibleRuleAsync(ct);
        var children = await Where(rule, "d.parent_document_id = @pid", [new NpgsqlParameter("pid", d.Id)]).OrderBy(x => x.Code).ToListAsync(ct);

        var relations = await db.Relations.AsNoTracking().Where(r => r.FromId == d.Id || r.ToId == d.Id).ToListAsync(ct);
        var others = await VisibleAsync(relations.Select(r => r.FromId == d.Id ? r.ToId : r.FromId).Distinct().ToList(), ct);
        var byId = others.ToDictionary(o => o.Id);
        var canManage = CanEdit(d);
        var related = relations
            .Where(r => byId.ContainsKey(r.FromId == d.Id ? r.ToId : r.FromId)) // never list documents the reader can't see
            .Select(r => r.FromId == d.Id
                ? new RelatedDocument(r.Id, r.Kind, "out", r.Kind, Link(byId[r.ToId], cats), canManage)
                : new RelatedDocument(r.Id, r.Kind, "in", RelationRules.Inverse(r.Kind), Link(byId[r.FromId], cats), canManage))
            .OrderBy(r => r.Label).ThenBy(r => r.Document.Code).ToList();

        var fields = await schema.FieldsForAsync(d.TypeCode, ct);
        var values = JsonNode.Parse(d.Custom) as JsonObject ?? [];
        var custom = fields.Where(f => f.Active).OrderBy(f => f.Sort).Select(f =>
        {
            var v = values[f.Key];
            var opt = v is JsonValue jv && jv.TryGetValue<string>(out var s) ? f.Options.FirstOrDefault(o => o.Value == s) : null;
            return new CustomFieldValue(f.Key, f.LabelEn, f.LabelAr, f.Type, v?.DeepClone(), opt?.En ?? v?.ToString(), opt?.Ar ?? v?.ToString(), f.Required);
        }).ToList();

        var canAssign = (canManage && permissions.Has(LibPermissions.Edit)) || permissions.Has(LibPermissions.PublishRetire);
        AssignmentDto? assignment = null;
        if (canAssign)
        {
            var rows = await db.Assignments.AsNoTracking().Where(a => a.DocumentId == d.Id).ToListAsync(ct);
            var people = await PeopleAsync(rows.Where(r => r.PrincipalType == "user").Select(r => r.PrincipalId), ct);
            assignment = new AssignmentDto(people.Values.OrderBy(p => p.NameEn).ToList(), rows.Where(r => r.PrincipalType == "group").Select(r => r.PrincipalId).ToList());
        }
        var views = await db.ViewStats.AsNoTracking().Where(v => v.DocumentId == d.Id).SumAsync(v => (long)v.Views, ct);
        return new DocumentDetail(item, parent is null ? null : Link(parent, cats), children.Select(x => Link(x, cats)).ToList(), related, custom,
            assignment, views, d.ReviewFrequencyMonths, d.MasterLanguage, d.Tags, canManage, canAssign);
    }

    /// <summary>Current published content of a visible document (Content and Attachments tabs). Same 404 rule as the detail.</summary>
    public async Task<PublishedContent> ContentAsync(string idOrCode, CancellationToken ct)
    {
        RequireReader();
        var d = await VisibleOrNotFoundAsync(idOrCode, ct);
        return await content.GetAsync(d.Id, ct) ?? new PublishedContent(d.Id, d.CurrentVersionLabel, [], []);
    }

    /// <summary>Signed download link for an attachment of a visible document; a file that isn't attached to it is 404.</summary>
    public async Task<FileInfoDto> AttachmentAsync(string idOrCode, Guid fileId, IFileService files, CancellationToken ct)
    {
        RequireReader();
        var d = await VisibleOrNotFoundAsync(idOrCode, ct);
        if (!await db.AttachmentTexts.AnyAsync(a => a.DocumentId == d.Id && a.FileId == fileId, ct)) throw new NotFoundException("document_not_found");
        return await files.GetAsync(fileId, ct) ?? throw new NotFoundException("document_not_found");
    }

    // ── IDocumentCatalogue ──────────────────────────────────────────────────────────────────────────────────────

    private static DocumentInfo Info(Document d) => new(d.Id, d.Code, d.TypeCode, d.ParentDocumentId, d.TitleEn, d.TitleAr, d.SummaryEn, d.SummaryAr,
        d.CategoryId, d.OwnerId, d.DepartmentCode, d.Classification, d.MasterLanguage, d.Languages, d.Status, d.ReviewFrequencyMonths,
        d.EffectiveDate, d.NextReviewDate, d.AttestationRequired, d.CurrentVersionLabel, d.TranslationStatus,
        JsonNode.Parse(d.Custom) as JsonObject ?? [], d.Tags, d.FrameworkIds, d.EverApproved, d.Version);

    public async Task<DocumentInfo?> GetAsync(Guid id, CancellationToken ct) =>
        await db.Documents.AsNoTracking().Where(d => d.Id == id).Select(d => d).FirstOrDefaultAsync(ct) is { } d ? Info(d) : null;

    public async Task<DocumentInfo?> GetByCodeAsync(string code, CancellationToken ct) =>
        await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Code == code.ToUpperInvariant(), ct) is { } d ? Info(d) : null;

    public async Task<IReadOnlyList<DocumentInfo>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        (await db.Documents.AsNoTracking().Where(d => ids.Contains(d.Id)).ToListAsync(ct)).Select(Info).ToList();

    public Task<bool> ExistsAsync(Guid id, CancellationToken ct) => db.Documents.AnyAsync(d => d.Id == id, ct);

    public async Task<IReadOnlyList<DocumentBrief>> ListBriefsAsync(IReadOnlyCollection<string> statuses, Guid? ownerId, CancellationToken ct)
    {
        var q = db.Documents.AsNoTracking().Where(d => statuses.Contains(d.Status));
        if (ownerId is { } owner) q = q.Where(d => d.OwnerId == owner);
        return await q.Select(d => new DocumentBrief(d.Id, d.Code, d.TypeCode, d.TitleEn, d.TitleAr, d.OwnerId, d.DepartmentCode, d.Status)).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Guid>> ListIdsAsync(CancellationToken ct) => await db.Documents.AsNoTracking().OrderBy(d => d.Code).Select(d => d.Id).ToListAsync(ct);

    public async Task<DocumentInfo?> GetForUserAsync(Guid id, CancellationToken ct) => (await VisibleAsync([id], ct)).FirstOrDefault() is { } d ? Info(d) : null;

    public async Task<IReadOnlyList<DocumentInfo>> ListChildrenAsync(Guid id, CancellationToken ct) =>
        (await db.Documents.AsNoTracking().Where(d => d.ParentDocumentId == id).OrderBy(d => d.Code).ToListAsync(ct)).Select(Info).ToList();

    public async Task<IReadOnlyList<DocumentRelationInfo>> GetRelationsAsync(Guid id, CancellationToken ct) =>
        await db.Relations.AsNoTracking().Where(r => r.FromId == id || r.ToId == id).Select(r => new DocumentRelationInfo(r.Id, r.FromId, r.ToId, r.Kind)).ToListAsync(ct);

    // ── Commands ────────────────────────────────────────────────────────────────────────────────────────────────

    private static IDictionary<string, string[]> Err(string field, string code) => new Dictionary<string, string[]> { [field] = [code] };

    public async Task<CreatedDocument> CreateAsync(CreateDocumentRequest r, CancellationToken ct)
    {
        if (r.CategoryId is null) throw new ValidationFailedException(Err("categoryId", "required"));
        if (string.IsNullOrWhiteSpace(r.DepartmentCode)) throw new ValidationFailedException(Err("departmentCode", "required"));
        await entitlements.CheckCanCreateAsync(Kernel.Tenancy.QuotaKinds.Documents, 1, ct); // TEN-05: creation only
        return await CreateDraftDocumentAsync(new CreateDocumentMeta(r.TypeCode, r.TitleEn, r.TitleAr, r.CategoryId.Value, r.DepartmentCode!,
            r.OwnerId ?? Me, r.Classification ?? Classifications.Internal, r.MasterLanguage ?? "en", r.ReviewFrequencyMonths, r.FrameworkIds, r.Custom,
            r.ParentId, r.SummaryEn, r.SummaryAr, r.Tags, r.AttestationRequired, r.RestrictedUserIds, r.RestrictedGroupIds), ct);
    }

    public async Task<CreatedDocument> CreateDraftDocumentAsync(CreateDocumentMeta m, CancellationToken ct)
    {
        permissions.Require(LibPermissions.Edit);
        var errors = new Dictionary<string, string[]>();
        var type = await types.GetAsync(m.TypeCode ?? "", ct);
        if (type is null || !type.Active) errors["typeCode"] = ["unknown"];
        var master = m.MasterLanguage is "ar" ? "ar" : "en";
        var title = master == "ar" ? m.TitleAr : m.TitleEn;
        if (string.IsNullOrWhiteSpace(title)) errors[master == "ar" ? "titleAr" : "titleEn"] = ["required"];
        if ((m.TitleEn?.Length ?? 0) > 300) errors["titleEn"] = ["max 300"];
        if ((m.TitleAr?.Length ?? 0) > 300) errors["titleAr"] = ["max 300"];
        if (!(await taxonomy.CategoriesAsync(ct)).Any(c => c.Id == m.CategoryId && c.Active)) errors["categoryId"] = ["unknown"];
        var dept = (m.DepartmentCode ?? "").Trim().ToUpperInvariant();
        if (await org.GetUnitAsync(dept, ct) is not { Active: true }) errors["departmentCode"] = ["unknown"];
        if (await users.GetAsync(m.OwnerId, ct) is not { Status: "active" }) errors["ownerId"] = ["unknown"];
        if (!Classifications.All.Contains(m.Classification)) errors["classification"] = ["unknown"];
        if (m.ReviewFrequencyMonths is < 1 or > 120) errors["reviewFrequencyMonths"] = ["1–120"];
        if (type is not null && m.Custom is { Count: > 0 })
        {
            // Required custom fields are enforced at submit (WF-05); types and options are checked now.
            var v = await schema.ValidateAsync(type.Code, m.Custom, ct);
            foreach (var e in v.Errors.Where(e => e.Code != "required")) errors[$"custom.{e.Key}"] = [e.Code];
        }
        Document? parent = null;
        if (m.ParentId is { } pid)
        {
            parent = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == pid, ct);
            if (parent is null) errors["parentId"] = ["unknown"];
            else if (type is not null && !RelationRules.ParentAllowed(parent.TypeCode, type.ParentTypeCodes)) throw new EpmsProblemException(422, "invalid_parent_type");
        }
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        var assignUsers = m.RestrictedUserIds ?? [];
        var assignGroups = m.RestrictedGroupIds ?? [];
        if (m.Classification == Classifications.Restricted && assignUsers.Count + assignGroups.Count == 0)
            throw new EpmsProblemException(422, "restricted_needs_assignment");

        // Commits on its own: a failed creation leaves a gap, never a reuse (BR-15). Codes held by seeded/imported documents are skipped.
        string code;
        do code = await codes.NextAsync(type!.Code, dept, ct);
        while (await db.Documents.AnyAsync(d => d.Code == code, ct));
        var now = clock.UtcNow;
        var id = Guid.CreateVersion7();
        await uow.ExecuteAsync(async c =>
        {
            var d = new Document
            {
                Id = id, Code = code, TypeCode = type.Code, ParentDocumentId = parent?.Id, TitleEn = Trim(m.TitleEn), TitleAr = Trim(m.TitleAr),
                SummaryEn = Trim(m.SummaryEn), SummaryAr = Trim(m.SummaryAr), CategoryId = m.CategoryId, OwnerId = m.OwnerId, DepartmentCode = dept,
                Classification = m.Classification, MasterLanguage = master, Languages = [master], Status = DocumentStatuses.Draft,
                ReviewFrequencyMonths = m.ReviewFrequencyMonths ?? type.ReviewMonths, AttestationRequired = m.AttestationRequired ?? type.AttestationDefault,
                TranslationStatus = "missing", Custom = (m.Custom ?? []).ToJsonString(), Tags = m.Tags?.Select(x => x.Trim().ToLowerInvariant()).Distinct().ToList() ?? [],
                FrameworkIds = m.FrameworkIds?.Distinct().ToList() ?? [], CreatedBy = viewers.CurrentUserId, CreatedAt = now, UpdatedAt = now,
            };
            db.Documents.Add(d);
            if (assignUsers.Count + assignGroups.Count > 0) await Assignments.ReplaceAsync(db, d, assignUsers, assignGroups, viewers.CurrentUserId, now, c);
            audit.Record("lib.document.created", "lib.document", code, after: new { code, type = type.Code, title = title, classification = m.Classification });
            outbox.Publish(new DocumentCreated(id, code, type.Code, m.OwnerId));
        }, ct);
        await indexer.ReindexAsync(id, ct);
        return new CreatedDocument(id, code);
    }

    private static string? Trim(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public async Task<DocumentDetail> PatchAsync(Guid id, PatchDocumentRequest r, string? ifMatch, CancellationToken ct)
    {
        await uow.ExecuteAsync(async c =>
        {
            var d = await db.Documents.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException("document_not_found");
            if (!RuleCompiler.Evaluate(await VisibleRuleAsync(c), Facts.Of(d))) throw new NotFoundException("document_not_found");
            if (!CanEdit(d)) throw new EpmsProblemException(403, "forbidden");
            Preconditions.Check(ifMatch, d.Version);

            var changed = new List<string>();
            var errors = new Dictionary<string, string[]>();
            void Set<T>(string name, T? value, Func<T?> get, Action<T?> set) { if (value is not null && !Equals(get(), value)) { set(value); changed.Add(name); } }
            Set("titleEn", Trim(r.TitleEn), () => d.TitleEn, v => d.TitleEn = v);
            Set("titleAr", Trim(r.TitleAr), () => d.TitleAr, v => d.TitleAr = v);
            Set("summaryEn", Trim(r.SummaryEn), () => d.SummaryEn, v => d.SummaryEn = v);
            Set("summaryAr", Trim(r.SummaryAr), () => d.SummaryAr, v => d.SummaryAr = v);
            if (r.CategoryId is { } cat && cat != d.CategoryId)
            {
                if (!(await taxonomy.CategoriesAsync(c)).Any(x => x.Id == cat && x.Active)) errors["categoryId"] = ["unknown"];
                else { d.CategoryId = cat; changed.Add("categoryId"); }
            }
            if (r.DepartmentCode is { } dept && dept.ToUpperInvariant() != d.DepartmentCode)
            {
                if (await org.GetUnitAsync(dept.ToUpperInvariant(), c) is not { Active: true }) errors["departmentCode"] = ["unknown"];
                else { d.DepartmentCode = dept.ToUpperInvariant(); changed.Add("departmentCode"); }
            }
            if (r.Classification is { } cls && cls != d.Classification)
            {
                if (!Classifications.All.Contains(cls)) errors["classification"] = ["unknown"];
                else { d.Classification = cls; changed.Add("classification"); }
            }
            if (r.ReviewFrequencyMonths is { } rf && rf != d.ReviewFrequencyMonths)
            {
                if (rf is < 1 or > 120) errors["reviewFrequencyMonths"] = ["1–120"]; else { d.ReviewFrequencyMonths = rf; changed.Add("reviewFrequencyMonths"); }
            }
            if (r.FrameworkIds is { } fw) { d.FrameworkIds = fw.Distinct().ToList(); changed.Add("frameworkIds"); }
            if (r.Tags is { } tags) { d.Tags = tags.Select(x => x.Trim().ToLowerInvariant()).Where(x => x.Length > 0).Distinct().ToList(); changed.Add("tags"); }
            if (r.Languages is { } langs) { d.Languages = langs.Where(l => l is "en" or "ar").Distinct().ToList(); changed.Add("languages"); }
            if (r.AttestationRequired is { } att && att != d.AttestationRequired) { d.AttestationRequired = att; changed.Add("attestationRequired"); }
            if (r.Custom is { } custom)
            {
                var v = await schema.ValidateAsync(d.TypeCode, custom, c);
                foreach (var e in v.Errors.Where(e => e.Code != "required")) errors[$"custom.{e.Key}"] = [e.Code];
                d.Custom = custom.ToJsonString(); changed.Add("custom");
            }
            if (r.ClearParent == true && d.ParentDocumentId is not null) { d.ParentDocumentId = null; changed.Add("parentId"); }
            else if (r.ParentId is { } pid && pid != d.ParentDocumentId)
            {
                var parent = await db.Documents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == pid, c) ?? throw new ValidationFailedException(Err("parentId", "unknown"));
                var type = await types.GetAsync(d.TypeCode, c);
                if (pid == d.Id || type is null || !RelationRules.ParentAllowed(parent.TypeCode, type.ParentTypeCodes)) throw new EpmsProblemException(422, "invalid_parent_type");
                d.ParentDocumentId = pid; changed.Add("parentId");
            }
            if (errors.Count > 0) throw new ValidationFailedException(errors);
            if (r.RestrictedUserIds is not null || r.RestrictedGroupIds is not null)
            {
                await Assignments.ReplaceAsync(db, d, r.RestrictedUserIds ?? [], r.RestrictedGroupIds ?? [], viewers.CurrentUserId, clock.UtcNow, c);
                changed.Add("assignment");
            }
            if (d.Classification == Classifications.Restricted && d.Acl.Count == 0) throw new EpmsProblemException(422, "restricted_needs_assignment");
            if (r.OwnerId is { } owner && owner != d.OwnerId) await ChangeOwnerAsync(d, owner, c);
            if (changed.Count == 0) return;
            d.Version++; d.UpdatedAt = clock.UtcNow;
            audit.Record("lib.document.updated", "lib.document", d.Code, after: new { fields = changed });
            outbox.Publish(new DocumentMetadataChanged(d.Id, d.Code, changed));
        }, ct);
        await indexer.ReindexAsync(id, ct);
        return await DetailAsync(id.ToString(), ct);
    }

    private async Task ChangeOwnerAsync(Document d, Guid owner, CancellationToken ct, string? reason = null)
    {
        if (await users.GetAsync(owner, ct) is not { Status: "active" }) throw new ValidationFailedException(Err("ownerId", "unknown"));
        var from = d.OwnerId;
        d.OwnerId = owner; d.OwnerInactive = false; d.Version++; d.UpdatedAt = clock.UtcNow;
        audit.Record("lib.document.owner_changed", "lib.document", d.Code, new { owner = from }, reason is null ? new { owner } : (object)new { owner, reason });
        outbox.Publish(new DocumentOwnerChanged(d.Id, d.Code, from, owner));
    }

    public async Task SetOwnerAsync(Guid documentId, Guid ownerId, CancellationToken ct)
    {
        await uow.ExecuteAsync(async c =>
        {
            var d = await db.Documents.FirstOrDefaultAsync(x => x.Id == documentId, c) ?? throw new NotFoundException("document_not_found");
            if (!CanEdit(d) && !permissions.Has(LibPermissions.ConfigDocuments)) throw new EpmsProblemException(403, "forbidden");
            if (d.OwnerId != ownerId) await ChangeOwnerAsync(d, ownerId, c);
        }, ct);
        await indexer.ReindexAsync(documentId, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        string code = "";
        await uow.ExecuteAsync(async c =>
        {
            var d = await db.Documents.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException("document_not_found");
            if (!RuleCompiler.Evaluate(await VisibleRuleAsync(c), Facts.Of(d))) throw new NotFoundException("document_not_found");
            if (!DeleteRule.CanDelete(d.Status, d.EverApproved)) throw new ConflictException("cannot_delete_approved");
            if (!CanDelete(d)) throw new EpmsProblemException(403, "forbidden");
            if (await db.Documents.AnyAsync(x => x.ParentDocumentId == id, c)) throw new ConflictException("has_children");
            code = d.Code;
            db.Documents.Remove(d);
            audit.Record("lib.document.deleted", "lib.document", d.Code, before: new { d.Code, d.TitleEn, d.Status });
            outbox.Publish(new DocumentDeleted(d.Id, d.Code));
        }, ct);
        await indexer.DeleteAsync(id, ct);
    }

    public Task DeleteNeverApprovedDraftAsync(Guid documentId, CancellationToken ct) => DeleteAsync(documentId, ct);

    // ── Relations ───────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<RelatedDocument>> RelationsAsync(string idOrCode, CancellationToken ct) => (await DetailAsync(idOrCode, ct)).Related;

    public async Task<RelatedDocument> AddRelationAsync(string idOrCode, AddRelationRequest r, CancellationToken ct)
    {
        var from = await VisibleOrNotFoundAsync(idOrCode, ct);
        var to = await VisibleOrNotFoundAsync(r.Target, ct);
        await AddRelationAsync(from.Id, to.Id, r.Kind, ct);
        // Built directly (not via DetailAsync), so adding a relation doesn't count as a read or a view.
        var rel = await db.Relations.AsNoTracking().FirstAsync(x => x.FromId == from.Id && x.ToId == to.Id && x.Kind == r.Kind, ct);
        return new RelatedDocument(rel.Id, rel.Kind, "out", rel.Kind, Link(to, await CategoriesAsync(ct)), CanEdit(from));
    }

    public async Task AddRelationAsync(Guid fromId, Guid toId, string kind, CancellationToken ct)
    {
        await uow.ExecuteAsync(async c =>
        {
            var from = await db.Documents.FirstOrDefaultAsync(x => x.Id == fromId, c) ?? throw new NotFoundException("document_not_found");
            if (!CanEdit(from)) throw new EpmsProblemException(403, "forbidden");
            if (!await db.Documents.AnyAsync(x => x.Id == toId, c)) throw new NotFoundException("document_not_found");
            var existing = await db.Relations.AsNoTracking().Select(x => new { x.FromId, x.ToId, x.Kind }).ToListAsync(c);
            var error = RelationRules.Check(fromId, toId, kind, existing.Select(x => (x.FromId, x.ToId, x.Kind)).ToList());
            if (error is "duplicate_relation") throw new ConflictException(error);
            if (error is not null) throw new EpmsProblemException(422, error);
            db.Relations.Add(new DocumentRelation { Id = Guid.CreateVersion7(), FromId = fromId, ToId = toId, Kind = kind, CreatedBy = viewers.CurrentUserId, CreatedAt = clock.UtcNow });
            audit.Record("lib.relation.added", "lib.document", from.Code, after: new { kind, to = toId });
            outbox.Publish(new DocumentRelationChanged(fromId, toId, kind, "added"));
        }, ct);
    }

    public async Task RemoveRelationAsync(Guid relationId, CancellationToken ct)
    {
        await uow.ExecuteAsync(async c =>
        {
            var rel = await db.Relations.FirstOrDefaultAsync(x => x.Id == relationId, c) ?? throw new NotFoundException();
            var from = await db.Documents.FirstAsync(x => x.Id == rel.FromId, c);
            var to = await db.Documents.FirstAsync(x => x.Id == rel.ToId, c);
            if (!CanEdit(from) && !CanEdit(to)) throw new EpmsProblemException(403, "forbidden");
            db.Relations.Remove(rel);
            audit.Record("lib.relation.removed", "lib.document", from.Code, before: new { rel.Kind, to = rel.ToId });
            outbox.Publish(new DocumentRelationChanged(rel.FromId, rel.ToId, rel.Kind, "removed"));
        }, ct);
    }

    // ── Lifecycle ───────────────────────────────────────────────────────────────────────────────────────────────

    public async Task RequestStatusAsync(Guid documentId, string to, string? reason, string actor, CancellationToken ct)
    {
        await uow.ExecuteAsync(async c =>
        {
            var d = await db.Documents.FirstOrDefaultAsync(x => x.Id == documentId, c) ?? throw new NotFoundException("document_not_found");
            if (!StatusTransitions.IsAllowed(d.Status, to)) throw new ConflictException("invalid_transition");
            var from = d.Status;
            d.Status = to;
            if (to == DocumentStatuses.Approved) d.EverApproved = true; // after this, delete is impossible (BR-13)
            d.Version++; d.UpdatedAt = clock.UtcNow;
            audit.Record("lib.document.status_changed", "lib.document", d.Code, new { status = from }, new { status = to, reason, actor });
            outbox.Publish(new DocumentStatusChanged(d.Id, d.Code, from, to, reason));
        }, ct);
        await indexer.ReindexAsync(documentId, ct);
    }

    public async Task SetVersionAsync(Guid documentId, string? versionLabel, Guid? publishedVersionId, CancellationToken ct, DateOnly? effectiveDate = null)
    {
        await uow.ExecuteAsync(async c =>
        {
            var d = await db.Documents.FirstOrDefaultAsync(x => x.Id == documentId, c) ?? throw new NotFoundException("document_not_found");
            d.CurrentVersionLabel = versionLabel;
            if (publishedVersionId is not null) d.CurrentPublishedVersionId = publishedVersionId;
            if (publishedVersionId is not null && effectiveDate is { } eff)
            {
                d.EffectiveDate = eff;
                if (d.ReviewFrequencyMonths is > 0 and var months) d.NextReviewDate = eff.AddMonths(months);
            }
            d.Version++; d.UpdatedAt = clock.UtcNow;
        }, ct);
        await indexer.ReindexAsync(documentId, ct);
    }

    public async Task SetReviewScheduleAsync(Guid documentId, int frequencyMonths, DateOnly? nextReviewDate, CancellationToken ct)
    {
        var changed = await uow.ExecuteAsync(async c =>
        {
            var d = await db.Documents.FirstOrDefaultAsync(x => x.Id == documentId, c) ?? throw new NotFoundException("document_not_found");
            if (d.ReviewFrequencyMonths == frequencyMonths && d.NextReviewDate == nextReviewDate) return false;
            d.ReviewFrequencyMonths = frequencyMonths; d.NextReviewDate = nextReviewDate;
            d.Version++; d.UpdatedAt = clock.UtcNow;
            return true;
        }, ct);
        if (changed) await indexer.ReindexAsync(documentId, ct);
    }

    public async Task TransferOwnerAsync(Guid documentId, Guid ownerId, string reason, CancellationToken ct)
    {
        await uow.ExecuteAsync(async c =>
        {
            var d = await db.Documents.FirstOrDefaultAsync(x => x.Id == documentId, c) ?? throw new NotFoundException("document_not_found");
            if (d.OwnerId != ownerId) await ChangeOwnerAsync(d, ownerId, c, reason);
        }, ct);
        await indexer.ReindexAsync(documentId, ct);
    }

    public async Task SetTranslationStatusAsync(Guid documentId, string status, CancellationToken ct)
    {
        if (status is not ("missing" or "in_progress" or "outdated" or "current")) throw new ValidationFailedException(new Dictionary<string, string[]> { ["status"] = ["invalid"] });
        var changed = await uow.ExecuteAsync(async c =>
        {
            var d = await db.Documents.FirstOrDefaultAsync(x => x.Id == documentId, c) ?? throw new NotFoundException("document_not_found");
            if (d.TranslationStatus == status) return false;
            d.TranslationStatus = status;
            d.Version++; d.UpdatedAt = clock.UtcNow;
            return true;
        }, ct);
        if (changed) await indexer.ReindexAsync(documentId, ct);
    }

    public async Task AddReviewersAsync(Guid documentId, IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        await uow.ExecuteAsync(async c =>
        {
            var d = await db.Documents.FirstOrDefaultAsync(x => x.Id == documentId, c) ?? throw new NotFoundException("document_not_found");
            var added = userIds.Distinct().Where(u => !d.ReviewerIds.Contains(u)).ToList();
            if (added.Count == 0) return false;
            d.ReviewerIds = [.. d.ReviewerIds, .. added];
            d.Version++; d.UpdatedAt = clock.UtcNow;
            // The search entry follows in a job after commit: an approval decision must not wait for the index refresh.
            var tenantId = tenant.TenantId;
            uow.AfterCommit(() => jobs.EnqueueForTenant<LibReindexJob>(tenantId, $"lib.reindex:{documentId:N}:{Guid.NewGuid():N}", new LibReindexJob.Args(documentId)));
            return true;
        }, ct);
    }

    public async Task SetExternalAudienceAsync(Guid documentId, IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        await uow.ExecuteAsync(async c =>
        {
            var d = await db.Documents.FirstOrDefaultAsync(x => x.Id == documentId, c) ?? throw new NotFoundException("document_not_found");
            var wanted = userIds.Distinct().Select(u => $"aud:{u}").Order(StringComparer.Ordinal).ToList();
            var current = d.Acl.Where(a => a.StartsWith("aud:")).Order(StringComparer.Ordinal).ToList();
            if (wanted.SequenceEqual(current)) return false;
            d.Acl = [.. d.Acl.Where(a => !a.StartsWith("aud:")), .. wanted];
            d.Version++; d.UpdatedAt = clock.UtcNow;
            var tenantId = tenant.TenantId;
            uow.AfterCommit(() => jobs.EnqueueForTenant<LibReindexJob>(tenantId, $"lib.reindex:{documentId:N}:{Guid.NewGuid():N}", new LibReindexJob.Args(documentId)));
            return true;
        }, ct);
    }
}

/// <summary>Re-indexes one document after a change that doesn't need to show in search at once (approval reviewers, M08).</summary>
internal sealed class LibReindexJob(LibIndexer indexer) : Kernel.Events.ITenantJob
{
    public sealed record Args(Guid DocumentId);

    public async Task RunAsync(Kernel.Events.TenantJobContext context, CancellationToken ct)
    {
        if (context.ArgsAs<Args>() is { } a) await indexer.ReindexAsync(a.DocumentId, ct);
    }
}
