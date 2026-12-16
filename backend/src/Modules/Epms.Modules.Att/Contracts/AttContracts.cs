using Epms.Kernel.Events;

namespace Epms.Modules.Att.Contracts;

public static class AttPermissions
{
    /// <summary>Acknowledge documents assigned to me (SRS §10 "Attest", scope Aud / Asg).</summary>
    public const string Attest = "att.attest";
    /// <summary>View attestation status: all, own_docs, team or own (SDC-05).</summary>
    public const string ViewStatus = "att.view_status";
    public const string ManageCampaigns = "att.manage_campaigns";
    /// <summary>Export evidence: all or own.</summary>
    public const string EvidenceExport = "evidence.export";
    public const string ConfigDocuments = "config.documents";
}

public sealed record AttestationStatusRow(Guid AttestationId, Guid UserId, Guid DocumentId, Guid VersionId, string VersionLabel, string Status,
    DateTimeOffset AssignedAt, DateTimeOffset DueAt, DateTimeOffset? CompletedAt, string? Language, bool Offline, Guid? CampaignId);

public sealed record AttestationRollup(int Assigned, int Completed, int Open, int Overdue, int Declined, int CompletionPct);

/// <summary>A person's progress in one active campaign (M12 My campaigns).</summary>
public sealed record UserCampaignProgress(Guid CampaignId, string NameEn, string? NameAr, int Done, int Total, DateTimeOffset? Due, bool Overdue);

public sealed record CampaignSummary(Guid Id, string NameEn, string? NameAr, string Status, string Kind, int Documents, int People, DateOnly StartsOn,
    DateOnly? DueOn, int? RollingDays, AttestationRollup Rollup);

/// <summary>Attestations and campaigns for other modules (docs/14: M12 My Tasks and the document panel, M15, M17, M18, M21). Not scoped by caller.</summary>
public interface IAttestationReader
{
    Task<IReadOnlyList<AttestationStatusRow>> OpenForUserAsync(Guid userId, CancellationToken ct);
    Task<AttestationStatusRow?> LatestAsync(Guid userId, Guid documentId, CancellationToken ct);
    Task<AttestationRollup> RollupForDocumentAsync(Guid documentId, CancellationToken ct);
    Task<IReadOnlyDictionary<string, AttestationRollup>> RollupByOrgUnitAsync(CancellationToken ct);
    Task<IReadOnlyList<CampaignSummary>> CampaignsAsync(CancellationToken ct);
    /// <summary>The user's latest request per document (cancelled ones left out): the My acknowledgment column, ring and "applicable to me".</summary>
    Task<IReadOnlyList<AttestationStatusRow>> LatestPerDocumentForUserAsync(Guid userId, CancellationToken ct);
    /// <summary>Requests the user completed since the given time (the "done this year" stat).</summary>
    Task<int> CompletedSinceAsync(Guid userId, DateTimeOffset since, CancellationToken ct);
    /// <summary>The user's progress in active campaigns that hold a request of theirs.</summary>
    Task<IReadOnlyList<UserCampaignProgress>> CampaignsForUserAsync(Guid userId, CancellationToken ct);
    /// <summary>Completion over the current requests of these people (the "team completion" stat).</summary>
    Task<AttestationRollup> RollupForUsersAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct);
    /// <summary>Rows for reporting projections (M17): one document's, the given ids, or every row when both are null (catch-up). Cancelled rows included.</summary>
    Task<IReadOnlyList<AttestationStatusRow>> ListForReportingAsync(Guid? documentId, IReadOnlyCollection<Guid>? attestationIds, CancellationToken ct);
}

/// <summary>An attestation as a chat card sees it (M20): whether it can be acknowledged without reading in EPMS, and the statement per language.</summary>
public sealed record ChannelAttestation(Guid Id, Guid DocumentId, string Status, bool CanAcknowledge, bool NeedsReading,
    IReadOnlyList<ChannelStatement> Statements);

public sealed record ChannelStatement(string Language, string Text, string Hash);

/// <summary>
/// Attest from chat (M20, INT-04): the current user's own request only, the same checks as the acknowledge endpoint. A request with read-proof,
/// a quiz or outstanding training is never acknowledgeable here (the card shows "Open to read" instead).
/// </summary>
public interface IChannelAttestation
{
    Task<ChannelAttestation?> GetAsync(Guid attestationId, CancellationToken ct);
    /// <summary>The latest open request of the current user for the document (attestation notifications name the document).</summary>
    Task<ChannelAttestation?> ForDocumentAsync(Guid documentId, CancellationToken ct);
    Task AcknowledgeAsync(Guid attestationId, string language, string statementHash, string channel, CancellationToken ct);
}

public static class EvidenceScopes
{
    public const string Document = "document", Version = "version", Campaign = "campaign", OrgUnit = "org_unit", User = "user";
    public static readonly string[] All = [Document, Version, Campaign, OrgUnit, User];
}

/// <summary>One row of attestation evidence (ATT-10). The CSV columns follow this order; M18 bundles the same rows into evidence packs.</summary>
public sealed record EvidenceRow(string UserName, string Email, string? EmployeeNo, string? OrgUnit, string DocumentCode, string DocumentTitle,
    string Version, string? Language, string Status, DateTimeOffset AssignedAt, DateTimeOffset DueAt, DateTimeOffset? CompletedAt, string? Ip,
    int? QuizScore, bool Offline, string? StatementHash, string? CancelReason, string? DeclineReason);

/// <summary>Evidence rows and files for a scope (docs/14; M18). Callers check permissions; rows are not scoped here.</summary>
public interface IAttestationEvidence
{
    Task<IReadOnlyList<EvidenceRow>> RowsAsync(string scope, string id, CancellationToken ct);
    Task<(byte[] Content, string FileName, string ContentType)> ExportAsync(string scope, string id, string format, string language, CancellationToken ct);
}

/// <summary>
/// "Has user X passed the quiz for version V" (docs/14, implemented by M11). A pass counts only for the version it was taken on (BR-21).
/// M10 registers a fallback with no quizzes; M11 registers the real gate after it, and the latest registration wins.
/// </summary>
public interface IQuizGate
{
    Task<QuizStatus> StatusAsync(Guid userId, Guid versionId, CancellationToken ct);
    async Task<bool> HasPassedAsync(Guid userId, Guid versionId, CancellationToken ct) => (await StatusAsync(userId, versionId, ct)).Passed;
}

/// <param name="Required">The version has a quiz ready to take.</param>
/// <param name="AttemptsAllowed">Null = unlimited (extra attempts granted are included).</param>
/// <param name="Score">The passing score, else the last score.</param>
public sealed record QuizStatus(bool Passed, int? Score, int PassMark, Guid? AttemptId, bool Required = false, int AttemptsUsed = 0, int? AttemptsAllowed = null)
{
    public int? AttemptsLeft => AttemptsAllowed is { } a ? Math.Max(0, a - AttemptsUsed) : null;
}

// ── Integration events (docs/14) ─────────────────────────────────────────────────────────────────────────────────

[IntegrationEvent("Att.Assigned")]
public sealed record AttAssigned(Guid DocumentId, Guid VersionId, Guid? PublicationId, Guid? CampaignId, string Source, int Count) : IntegrationEvent;
[IntegrationEvent("Att.Opened")]
public sealed record AttOpened(Guid AttestationId, Guid UserId, Guid DocumentId) : IntegrationEvent;
[IntegrationEvent("Att.ReadProofMet")]
public sealed record AttReadProofMet(Guid AttestationId, Guid UserId, Guid DocumentId) : IntegrationEvent;
[IntegrationEvent("Att.Completed")]
public sealed record AttCompleted(Guid AttestationId, Guid UserId, Guid DocumentId, Guid VersionId, string Language, bool Late, bool Offline) : IntegrationEvent;
[IntegrationEvent("Att.Declined")]
public sealed record AttDeclined(Guid AttestationId, Guid UserId, Guid DocumentId, Guid VersionId, string Reason) : IntegrationEvent;
[IntegrationEvent("Att.Overdue")]
public sealed record AttOverdue(IReadOnlyList<Guid> AttestationIds) : IntegrationEvent;
[IntegrationEvent("Att.Escalated")]
public sealed record AttEscalated(Guid AttestationId, Guid UserId, Guid DocumentId, int Level, Guid RecipientId) : IntegrationEvent;
[IntegrationEvent("Att.Cancelled")]
public sealed record AttCancelled(IReadOnlyList<Guid> AttestationIds, string Reason) : IntegrationEvent;
[IntegrationEvent("Att.OfflineRecorded")]
public sealed record AttOfflineRecorded(Guid AttestationId, Guid UserId, Guid DocumentId, Guid VersionId, Guid EvidenceFileId) : IntegrationEvent;
[IntegrationEvent("Att.DisciplinaryThresholdReached")]
public sealed record AttDisciplinaryThresholdReached(Guid CaseId, Guid AttestationId, Guid UserId, Guid DocumentId, string Trigger, string Channel) : IntegrationEvent;

/// <summary>HTML → A4 PDF through the document converter, with the embedded Figtree/Almarai fonts (shared by evidence exports: M10, M15).</summary>
public interface IPdfRenderer
{
    /// <summary>@font-face rules to put in the page's style element.</summary>
    string FontCss { get; }
    /// <summary>503 pdf_unavailable when the converter is down.</summary>
    Task<byte[]> RenderAsync(string html, string footer, CancellationToken ct);
}
