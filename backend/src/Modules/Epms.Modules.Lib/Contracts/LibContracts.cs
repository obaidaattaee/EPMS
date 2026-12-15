using System.Text.Json.Nodes;
using Epms.Kernel.Events;

namespace Epms.Modules.Lib.Contracts;

public static class LibPermissions
{
    public const string ViewPublished = "doc.view_published";
    public const string ViewDrafts = "doc.view_drafts";
    public const string Edit = "doc.edit";
    public const string PublishRetire = "pub.publish_retire";
    public const string ConfigDocuments = "config.documents";
}

public static class DocumentStatuses
{
    public const string Draft = "draft", InReview = "in_review", Approved = "approved", Published = "published",
        UnderRevision = "under_revision", Retired = "retired", Archived = "archived";
    public static readonly string[] All = [Draft, InReview, Approved, Published, UnderRevision, Retired, Archived];
    /// <summary>
    /// Statuses readers with doc.view_published see; every other status needs doc.view_drafts. Under revision is on both sides:
    /// the published version stays in force while the new draft is prepared (SRS §6.3).
    /// </summary>
    public static readonly string[] PublishedSide = [Published, UnderRevision, Retired];
    public static readonly string[] DraftSide = [Draft, InReview, Approved, UnderRevision, Archived];
}

public static class Classifications
{
    public const string Public = "public", Internal = "internal", Confidential = "confidential", Restricted = "restricted";
    public static readonly string[] All = [Public, Internal, Confidential, Restricted];
    /// <summary>Reads of these are written to the audit trail (AUD-01).</summary>
    public static bool ReadAudited(string c) => c is Confidential or Restricted;
}

public static class RelationKinds
{
    public const string Supports = "supports", Supersedes = "supersedes", References = "references", Implements = "implements";
    public static readonly string[] All = [Supports, Supersedes, References, Implements];
}

// ── Visibility rule: one definition, compiled to SQL, an OpenSearch filter and an in-memory check ───────────────

/// <summary>Document fields a visibility or applicability rule may test.</summary>
public static class RuleFields
{
    public const string Status = "status", Classification = "classification", Owner = "owner", Acl = "acl", Reviewers = "reviewers",
        Department = "department", Attestation = "attestation", Id = "id";
}

/// <summary>
/// A boolean rule over document fields (SDC-14). Built once per caller and compiled to a SQL predicate (lists, counts), an
/// OpenSearch filter (search, facets, suggestions) and an in-memory check (single reads), so the three can never disagree.
/// </summary>
public abstract record DocRule
{
    public static readonly DocRule True = new AllOfRule([]);
    public static readonly DocRule False = new AnyOfRule([]);
    public static DocRule In(string field, params string[] values) => new InRule(field, values);
    public static DocRule Any(params DocRule[] rules) => Simplify(new AnyOfRule(rules));
    public static DocRule All(params DocRule[] rules) => Simplify(new AllOfRule(rules));
    public static DocRule Not(DocRule rule) => new NotRule(rule);

    private static DocRule Simplify(DocRule r) => r switch
    {
        AnyOfRule a when a.Rules.Any(IsTrue) => True,
        AnyOfRule a when a.Rules.Any(IsFalse) => Any(a.Rules.Where(x => !IsFalse(x)).ToArray()),
        AnyOfRule { Rules.Count: 1 } a => a.Rules[0],
        AllOfRule a when a.Rules.Any(IsFalse) => False,
        AllOfRule a when a.Rules.Any(IsTrue) => All(a.Rules.Where(x => !IsTrue(x)).ToArray()),
        AllOfRule { Rules.Count: 1 } a => a.Rules[0],
        _ => r,
    };

    public static bool IsTrue(DocRule r) => r is AllOfRule { Rules.Count: 0 };
    public static bool IsFalse(DocRule r) => r is AnyOfRule { Rules.Count: 0 } or InRule { Values.Count: 0 };
}

public sealed record InRule(string Field, IReadOnlyList<string> Values) : DocRule;
public sealed record AnyOfRule(IReadOnlyList<DocRule> Rules) : DocRule;
public sealed record AllOfRule(IReadOnlyList<DocRule> Rules) : DocRule;
public sealed record NotRule(DocRule Rule) : DocRule;

/// <summary>The fields of one document as a rule sees them (multi-valued fields hold several values).</summary>
public sealed record DocFacts(string Status, string Classification, Guid OwnerId, IReadOnlyCollection<string> Acl,
    IReadOnlyCollection<Guid> ReviewerIds, string DepartmentCode, bool AttestationRequired, Guid Id = default);

// ── Documents ──────────────────────────────────────────────────────────────────────────────────────────────────

public sealed record DocumentInfo(Guid Id, string Code, string TypeCode, Guid? ParentId, string? TitleEn, string? TitleAr, string? SummaryEn,
    string? SummaryAr, Guid CategoryId, Guid OwnerId, string DepartmentCode, string Classification, string MasterLanguage,
    IReadOnlyList<string> Languages, string Status, int? ReviewFrequencyMonths, DateOnly? EffectiveDate, DateOnly? NextReviewDate,
    bool AttestationRequired, string? CurrentVersionLabel, string TranslationStatus, JsonObject Custom, IReadOnlyList<string> Tags,
    IReadOnlyList<string> FrameworkIds, bool EverApproved, long Version)
{
    public string Title(string lang) => (lang == "ar" ? TitleAr ?? TitleEn : TitleEn ?? TitleAr) ?? Code;
}

public sealed record DocumentRelationInfo(Guid Id, Guid FromId, Guid ToId, string Kind);

/// <summary>Read documents and metadata (docs/14). The plain reads trust the caller; <see cref="GetForUserAsync"/> applies visibility.</summary>
public interface IDocumentCatalogue
{
    Task<DocumentInfo?> GetAsync(Guid id, CancellationToken ct);
    Task<DocumentInfo?> GetByCodeAsync(string code, CancellationToken ct);
    Task<IReadOnlyList<DocumentInfo>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct);
    Task<bool> ExistsAsync(Guid id, CancellationToken ct);
    /// <summary>Every document id of the tenant, by code (seeders and per-tenant jobs; no visibility filter).</summary>
    Task<IReadOnlyList<Guid>> ListIdsAsync(CancellationToken ct);
    /// <summary>The document if the current user may see it; null otherwise (never reveals that it exists).</summary>
    Task<DocumentInfo?> GetForUserAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<DocumentInfo>> ListChildrenAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<DocumentRelationInfo>> GetRelationsAsync(Guid id, CancellationToken ct);
    /// <summary>The few fields list screens need, for documents in the given statuses, optionally only one owner's (no visibility filter:
    /// the caller applies its own scope). Reads only these columns, so it stays cheap for thousands of documents.</summary>
    Task<IReadOnlyList<DocumentBrief>> ListBriefsAsync(IReadOnlyCollection<string> statuses, Guid? ownerId, CancellationToken ct);
}

public sealed record DocumentBrief(Guid Id, string Code, string TypeCode, string? TitleEn, string? TitleAr, Guid OwnerId, string DepartmentCode, string Status)
{
    public string Title(string lang) => (lang == "ar" ? TitleAr ?? TitleEn : TitleEn ?? TitleAr) ?? Code;
}

public sealed record CreateDocumentMeta(string TypeCode, string? TitleEn, string? TitleAr, Guid CategoryId, string DepartmentCode, Guid OwnerId,
    string Classification, string MasterLanguage = "en", int? ReviewFrequencyMonths = null, IReadOnlyList<string>? FrameworkIds = null,
    JsonObject? Custom = null, Guid? ParentId = null, string? SummaryEn = null, string? SummaryAr = null, IReadOnlyList<string>? Tags = null,
    bool? AttestationRequired = null, IReadOnlyList<Guid>? RestrictedUserIds = null, IReadOnlyList<Guid>? RestrictedGroupIds = null);

public sealed record CreatedDocument(Guid Id, string Code);

/// <summary>Create and change documents (M04 wizard, M13 ownership transfer). Every call is permission-checked, audited and evented.</summary>
public interface IDocumentCommands
{
    Task<CreatedDocument> CreateDraftDocumentAsync(CreateDocumentMeta meta, CancellationToken ct);
    Task SetOwnerAsync(Guid documentId, Guid ownerId, CancellationToken ct);
    Task AddRelationAsync(Guid fromId, Guid toId, string kind, CancellationToken ct);
    Task RemoveRelationAsync(Guid relationId, CancellationToken ct);
    Task DeleteNeverApprovedDraftAsync(Guid documentId, CancellationToken ct);
}

/// <summary>
/// Document status transitions (LIB-04, SRS §6.3). Owning modules request them: M08 in review / approved / back to draft,
/// M09 published / retired / withdrawn, M04 under revision, M13 archived. Anything else is 409 invalid_transition.
/// </summary>
public interface IDocumentLifecycle
{
    Task RequestStatusAsync(Guid documentId, string to, string? reason, string actor, CancellationToken ct);
    /// <summary>
    /// The version label and published version (from M05's Ver.* events). With an effective date (a publish), the document takes it and its next
    /// review date is computed from it and the review frequency (REV-01).
    /// </summary>
    Task SetVersionAsync(Guid documentId, string? versionLabel, Guid? publishedVersionId, CancellationToken ct, DateOnly? effectiveDate = null);
    /// <summary>M13: the review schedule is owned by Rev; this mirrors it on the document for lists and search. System call, no permission check.</summary>
    Task SetReviewScheduleAsync(Guid documentId, int frequencyMonths, DateOnly? nextReviewDate, CancellationToken ct);
    /// <summary>M13 (REV-06, BR-12): ownership transfer by the system (leaver or mover). Audited as lib.document.owner_changed with the reason.</summary>
    Task TransferOwnerAsync(Guid documentId, Guid ownerId, string reason, CancellationToken ct);
    /// <summary>The Documents list translation column (M06): missing / in_progress / outdated / current.</summary>
    Task SetTranslationStatusAsync(Guid documentId, string status, CancellationToken ct);
    /// <summary>
    /// M08: people given an approval task on the document join its reviewers, so the "assigned" draft scope (doc.view_drafts:asg)
    /// lets them see it, and their notifications carry the real title (NTF-04).
    /// </summary>
    Task AddReviewersAsync(Guid documentId, IReadOnlyCollection<Guid> userIds, CancellationToken ct);
    /// <summary>
    /// M09: the external people in the audience of the document's publication (PUB-06). They are stored as <c>aud:{userId}</c> ACL entries,
    /// apart from the explicit Restricted assignment, so an external user sees exactly the documents assigned to them. Replaces the list.
    /// </summary>
    Task SetExternalAudienceAsync(Guid documentId, IReadOnlyCollection<Guid> userIds, CancellationToken ct);
}

/// <summary>"Can user X see document Y" (classification, BR-11), and the same rule as a filter.</summary>
public interface IDocumentVisibility
{
    Task<bool> CanSeeAsync(Guid userId, Guid documentId, CancellationToken ct);
    /// <summary>Which of these users may see the document (same rule as <see cref="CanSeeAsync"/>, batched for notification fan-out).</summary>
    Task<IReadOnlySet<Guid>> WhoCanSeeAsync(Guid documentId, IReadOnlyCollection<Guid> userIds, CancellationToken ct);
    /// <summary>The visibility rule of a user (the current user when null).</summary>
    Task<DocRule> BuildFilterAsync(Guid? userId, CancellationToken ct);
    Task SetRestrictedAssignmentAsync(Guid documentId, IReadOnlyCollection<Guid> userIds, IReadOnlyCollection<Guid> groupIds, CancellationToken ct);
}

/// <summary>Port implemented by M15: the tenant's frameworks (filters, chips, the metadata form). Without it the catalogue lists none.</summary>
public interface IFrameworkDirectory
{
    Task<IReadOnlyList<Application.FrameworkRef>> ListAsync(CancellationToken ct);
}

/// <summary>Framework and control tags derived from M15 mappings (LIB-02 "Related frameworks", LIB-06 control filter). Derived data: no
/// optimistic-concurrency bump, no audit (the mapping change is audited by M15); the search entry is refreshed.</summary>
public interface IDocumentControlTags
{
    Task SetAsync(Guid documentId, IReadOnlyList<string> frameworkKeys, IReadOnlyList<string> controlCodes, CancellationToken ct);
}

/// <summary>Re-index requests from modules that change what a document's search entry holds (content, translations, mappings).</summary>
public interface IDocumentIndexer
{
    Task ReindexAsync(Guid documentId, CancellationToken ct);
}

/// <summary>
/// Extension point: "applicable to me" (the Library's default tab). M03 ships a provisional rule (attestation required and published,
/// or the document's department is the user's unit or an ancestor). M09 registers its audience-based rule, which replaces it.
/// </summary>
public interface IApplicabilityRule
{
    Task<bool> IsApplicableAsync(Guid userId, Guid documentId, CancellationToken ct);
    Task<DocRule> BuildFilterAsync(Guid userId, CancellationToken ct);
}

/// <summary>Documents governed by a publication (M09), and those of them whose audience holds the user.</summary>
public sealed record AudienceMembershipView(IReadOnlyCollection<Guid> GovernedDocumentIds, IReadOnlyCollection<Guid> MemberDocumentIds);

/// <summary>
/// Port implemented by M09. "Applicable to me" follows the audience for documents published through M09; documents without a
/// publication (imported or seeded before M09) keep the provisional rule.
/// </summary>
public interface IAudienceMembership
{
    Task<AudienceMembershipView> ForUserAsync(Guid userId, CancellationToken ct);
}

/// <summary>Port implemented by M10: documents holding an attestation request for the user (open or completed) apply to them too (M12 §5, PRT-03).</summary>
public interface IAssignedDocuments
{
    Task<IReadOnlyCollection<Guid>> ForUserAsync(Guid userId, CancellationToken ct);
}

// ── Published content (owned by M05; M03 registers a seed implementation behind a dev flag until then) ──────────────

public sealed record PublishedClause(string StableKey, string Number, bool Heading, string? TextEn, string? TextAr);
public sealed record PublishedAttachment(Guid FileId, string Name, string Text);
public sealed record PublishedContent(Guid DocumentId, string? VersionLabel, IReadOnlyList<PublishedClause> Clauses,
    IReadOnlyList<PublishedAttachment> Attachments);

/// <summary>Current published content of a document, for reading and search (docs/14: owned by M05).</summary>
public interface IPublishedContentProvider
{
    Task<PublishedContent?> GetAsync(Guid documentId, CancellationToken ct);
}

/// <summary>
/// Content that came with a document from outside the editor (bulk import, migration, seed): clause text and extracted attachment
/// text kept by Lib. M05 uses it when a published version has no editor content of its own.
/// </summary>
public interface ILegacyContentProvider
{
    Task<PublishedContent?> GetAsync(Guid documentId, CancellationToken ct);
}

/// <summary>
/// Content of a never-published draft for search (M04 registers it): the draft clauses and the text extracted from an uploaded source.
/// Search applies the same visibility rule, so only people who may see the draft find it. Documents under revision stay indexed by
/// their published content only.
/// </summary>
public interface IDraftContentProvider
{
    Task<PublishedContent?> GetAsync(Guid documentId, CancellationToken ct);
}

/// <summary>
/// Plain text of Word and PDF files for search (LIB-05; M04 implements it with OpenXML and PdfPig). Empty when the file can't be read; scanned
/// images without a text layer stay unsearchable until OCR (M23).
/// </summary>
public interface IAttachmentTextExtractor
{
    string Extract(string name, byte[] content);
}

// ── Integration events ───────────────────────────────────────────────────────────────────────────────────────────

[IntegrationEvent("Lib.DocumentCreated")] public sealed record DocumentCreated(Guid DocumentId, string Code, string TypeCode, Guid OwnerId) : IntegrationEvent;
[IntegrationEvent("Lib.DocumentMetadataChanged")] public sealed record DocumentMetadataChanged(Guid DocumentId, string Code, IReadOnlyList<string> Fields) : IntegrationEvent;
[IntegrationEvent("Lib.DocumentStatusChanged")] public sealed record DocumentStatusChanged(Guid DocumentId, string Code, string From, string To, string? Reason) : IntegrationEvent;
[IntegrationEvent("Lib.DocumentOwnerChanged")] public sealed record DocumentOwnerChanged(Guid DocumentId, string Code, Guid From, Guid To) : IntegrationEvent;
[IntegrationEvent("Lib.DocumentRelationChanged")] public sealed record DocumentRelationChanged(Guid FromId, Guid ToId, string Kind, string Change) : IntegrationEvent;
[IntegrationEvent("Lib.DocumentDeleted")] public sealed record DocumentDeleted(Guid DocumentId, string Code) : IntegrationEvent;
[IntegrationEvent("Lib.ImportCompleted")] public sealed record LibImportCompleted(Guid ImportId, int Created, int Skipped) : IntegrationEvent;
