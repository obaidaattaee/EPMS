using Epms.Kernel.Events;

namespace Epms.Modules.Versions.Contracts;

public sealed record DocumentVersionInfo(Guid Id, Guid DocumentId, string Status, string ProvisionalLabel, Guid? BasedOnVersionId, string? BasedOnLabel,
    Guid AuthorId, IReadOnlyList<Guid> CoAuthorIds, IReadOnlyList<Guid> Editors, DateTimeOffset CreatedAt, DateTimeOffset? LastSavedAt, long Version)
{
    public bool IsDraft => Status == "draft";
    public bool CanBeEditedBy(Guid userId) => AuthorId == userId || CoAuthorIds.Contains(userId);
}

/// <summary>Read versions (docs/14, owned by M05; M04 implements the draft skeleton).</summary>
public interface IVersionQueries
{
    Task<DocumentVersionInfo?> GetAsync(Guid versionId, CancellationToken ct);
    /// <summary>The open draft of a document, if any.</summary>
    Task<DocumentVersionInfo?> GetDraftAsync(Guid documentId, CancellationToken ct);
    Task<IReadOnlyList<DocumentVersionInfo>> ListAsync(Guid documentId, CancellationToken ct);
}

/// <summary>Start revisions and record who edited (docs/14). Callers check permissions; these calls only enforce version rules.</summary>
public interface IVersionCommands
{
    /// <summary>Creates the draft version of a document. 409 draft_exists when one is open.</summary>
    Task<DocumentVersionInfo> CreateDraftAsync(Guid documentId, Guid authorId, string? currentLabel, Guid? basedOnVersionId, CancellationToken ct);
    /// <summary>Adds users to the draft's editors (everyone who saved content; feeds SoD). Returns the users added now.</summary>
    Task<IReadOnlyList<Guid>> RecordEditorsAsync(Guid versionId, IReadOnlyCollection<Guid> userIds, DateTimeOffset savedAt, CancellationToken ct);
    Task SetCoAuthorsAsync(Guid versionId, IReadOnlyCollection<Guid> userIds, CancellationToken ct);
}

[IntegrationEvent("Ver.VersionCreated")]
public sealed record VersionCreated(Guid VersionId, Guid DocumentId, string ProvisionalLabel, Guid? BasedOnVersionId) : IntegrationEvent;
