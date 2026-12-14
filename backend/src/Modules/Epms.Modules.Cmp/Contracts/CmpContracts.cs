using Epms.Kernel.Events;

namespace Epms.Modules.Cmp.Contracts;

/// <summary>M15 permission keys (SDC-23). One catalogue key with scopes: <c>all</c> manages frameworks and every mapping, <c>own_docs</c>
/// maps only documents the user owns (no framework editing), <c>view</c> reads everything and changes nothing.</summary>
public static class CmpPermissions
{
    public const string Manage = "cmp.manage_mapping";
    public const string EvidenceExport = "evidence.export";
}

public static class CmpFlags
{
    /// <summary>AI mapping suggestions (AI-07): the inbox is hidden and its endpoints answer 403 feature_disabled when off.</summary>
    public const string AiMapping = "ai.mapping";
}

public sealed record DomainInfo(Guid Id, string Code, string? NameEn, string? NameAr, int Sort, int Controls, int Mapped);

public sealed record FrameworkInfo(Guid Id, string Key, string Short, string? NameEn, string? NameAr, string? AuthorityEn, string? AuthorityAr, string Version,
    string Kind, string Color, bool Active, Guid? PredecessorId, int Controls, int Mapped, int Full, int Partial, int Pct, IReadOnlyList<DomainInfo> Domains);

public sealed record ControlInfo(Guid Id, Guid FrameworkId, string FrameworkShort, Guid DomainId, string Code, string? TitleEn, string? TitleAr,
    string? TextEn, string? TextAr, string Status, string Coverage, bool ViaEquivalence);

/// <summary>Frameworks with live readiness (M03 library filter, M04 templates, M17, M18, M22). Only current (not superseded) versions.</summary>
public interface IFrameworkQuery
{
    Task<IReadOnlyList<FrameworkInfo>> ListAsync(bool activeOnly, CancellationToken ct);
    Task<FrameworkInfo?> GetAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<ControlInfo>> ControlsAsync(Guid frameworkId, CancellationToken ct);
}

public interface IControlQuery
{
    /// <summary>A control of a current framework by code (codes are unique per framework; the first active framework wins on a clash).</summary>
    Task<ControlInfo?> GetByCodeAsync(string code, CancellationToken ct);
    Task<ControlInfo?> GetAsync(Guid id, CancellationToken ct);
}

public sealed record MappingInfo(Guid Id, Guid ControlId, string ControlCode, string? ControlTitleEn, string? ControlTitleAr, Guid FrameworkId, string FrameworkShort,
    string FrameworkColor, Guid DocumentId, string? ClauseStableKey, string? ClauseNumber, string Coverage, Guid MappedBy, DateTimeOffset MappedAt,
    bool AiSuggested, string? Note, IReadOnlyList<string> ExternalRefs);

/// <summary>"Control mapping impact" for the approval screen: a control whose level changes once the document's draft is published.</summary>
public sealed record MappingImpact(string ControlCode, string FrameworkShort, string From, string To);

public interface IMappingQuery
{
    Task<IReadOnlyList<MappingInfo>> ForDocumentAsync(Guid documentId, CancellationToken ct);
    Task<IReadOnlyList<MappingInfo>> ForControlAsync(Guid controlId, CancellationToken ct);
    Task<IReadOnlyList<MappingInfo>> ForClauseAsync(Guid documentId, string stableKey, CancellationToken ct);
    /// <summary>The coverage a control would reach if the document were published now, against what it has today (M08 approval context).</summary>
    Task<IReadOnlyList<MappingImpact>> ImpactAsync(Guid documentId, CancellationToken ct);
}

public sealed record HeatCell(Guid DomainId, string? NameEn, string? NameAr, int Controls, int Mapped, int Pct);
public sealed record HeatRow(Guid FrameworkId, string Short, string? NameEn, string? NameAr, string Color, int Pct, IReadOnlyList<HeatCell> Cells);
public sealed record GapControl(Guid Id, string Code, string? TitleEn, string? TitleAr, Guid FrameworkId, string FrameworkShort);
public sealed record GapDocument(Guid Id, string Code, string? TitleEn, string? TitleAr);
public sealed record CoverageGaps(IReadOnlyList<GapControl> Controls, IReadOnlyList<GapDocument> Documents);
public sealed record TrendPoint(DateOnly Date, int Pct);

/// <summary>Coverage for M17 and the dashboard "Framework readiness". Active, current frameworks only.</summary>
public interface ICoverageQuery
{
    Task<FrameworkInfo?> FrameworkAsync(Guid frameworkId, CancellationToken ct);
    Task<IReadOnlyList<HeatRow>> HeatmapAsync(CancellationToken ct);
    Task<CoverageGaps> GapsAsync(CancellationToken ct);
    /// <summary>Daily snapshots (newest last); without a framework, the average over active frameworks per day.</summary>
    Task<IReadOnlyList<TrendPoint>> TrendAsync(Guid? frameworkId, int days, CancellationToken ct);
}

/// <summary>One clause → control suggestion from M22 (the control by id or by code within a framework short code).</summary>
public sealed record SuggestionInput(Guid DocumentId, string? ClauseStableKey, string? ClauseNumber, string? ExcerptEn, string? ExcerptAr, Guid? ControlId,
    string? ControlCode, decimal Confidence, string Model);

/// <summary>Where M22 drops AI mapping suggestions (AI-07). Duplicates of an open suggestion for the same clause and control are skipped.
/// Nothing is mapped until a person accepts (SDC-15, BR-20).</summary>
public interface IMappingSuggestionSink
{
    Task<int> AddAsync(IReadOnlyList<SuggestionInput> suggestions, CancellationToken ct);
}

public sealed record EvidenceDocument(Guid DocumentId, string Code, string? TitleEn, string? TitleAr, string? Version, string Status, DateOnly? ApprovedOn,
    DateOnly? NextReview, int? AttestationPct, string Coverage, string? ClauseNumber, IReadOnlyList<string> ExternalRefs);
public sealed record ControlEvidence(ControlInfo Control, string FrameworkName, string? DomainName, IReadOnlyList<EvidenceDocument> Documents, DateTimeOffset GeneratedAt);

/// <summary>Control-level evidence (CMP-09) for M18's multi-control packs. The period is reserved for M18 (attestation as of a date).</summary>
public interface IControlEvidenceProvider
{
    Task<ControlEvidence?> BuildAsync(Guid controlId, DateOnly? asOf, CancellationToken ct);
}

// ── Integration events (docs/14) ─────────────────────────────────────────────────────────────────────────────────────

[IntegrationEvent("Cmp.FrameworkCreated")]
public sealed record FrameworkCreated(Guid FrameworkId, string Short, string Version, string Kind) : IntegrationEvent;

[IntegrationEvent("Cmp.FrameworkImported")]
public sealed record FrameworkImported(Guid FrameworkId, Guid? PredecessorId, int Added, int Changed, int Removed, IReadOnlyList<Guid> ImpactedDocumentIds) : IntegrationEvent;

[IntegrationEvent("Cmp.FrameworkActivated")]
public sealed record FrameworkActivated(Guid FrameworkId, bool Active) : IntegrationEvent;

[IntegrationEvent("Cmp.MappingAdded")]
public sealed record MappingAdded(Guid MappingId, Guid ControlId, string ControlCode, Guid DocumentId, string? ClauseStableKey, string Coverage, bool AiSuggested) : IntegrationEvent;

[IntegrationEvent("Cmp.MappingRemoved")]
public sealed record MappingRemoved(Guid MappingId, Guid ControlId, string ControlCode, Guid DocumentId, string? ClauseStableKey) : IntegrationEvent;

[IntegrationEvent("Cmp.CoverageChanged")]
public sealed record CoverageChanged(Guid FrameworkId, int Pct) : IntegrationEvent;
