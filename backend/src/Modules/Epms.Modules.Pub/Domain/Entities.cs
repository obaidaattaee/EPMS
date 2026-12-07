using Epms.Kernel.Data;

namespace Epms.Modules.Pub.Domain;

public sealed class AudienceRuleRow : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    /// <summary>JSON array of <see cref="Contracts.AudienceLine"/>.</summary>
    public string Rules { get; set; } = "[]";
    public bool Dynamic { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Publication : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public Guid VersionId { get; set; }
    public string VersionLabel { get; set; } = "";
    public string ChangeClass { get; set; } = "major";
    public List<string> Languages { get; set; } = [];
    public string Status { get; set; } = "";
    public DateTimeOffset EffectiveAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public Guid? PublishedBy { get; set; }
    public Guid? RequestedBy { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public Guid AudienceRuleId { get; set; }
    public int AudienceCountAtPublish { get; set; }
    public bool Silent { get; set; }
    public bool AttestationRequired { get; set; }
    public int AttestationDueDays { get; set; } = 14;
    public string Frequency { get; set; } = "each_major";
    public int? FrequencyMonths { get; set; }
    /// <summary>JSON <see cref="Contracts.ReadProof"/>.</summary>
    public string ReadProof { get; set; } = "{}";
    public bool QuizRequired { get; set; }
    public Guid? CampaignId { get; set; }
    public bool MasterOnlyBanner { get; set; }
    public bool ExternalVisible { get; set; }
    public bool Public { get; set; }
    public bool Materialising { get; set; }
    public int MaterialisedCount { get; set; }
    public DateTimeOffset? NotifiedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public long Version { get; set; } = 1;
}

public sealed class PublicationLanguage : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid PublicationId { get; set; }
    public Guid DocumentId { get; set; }
    public string Language { get; set; } = "";
    public string Status { get; set; } = "";
}

public sealed class AudienceMember : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid PublicationId { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset AddedAt { get; set; }
    public DateTimeOffset? RemovedAt { get; set; }
    public string Reason { get; set; } = "initial";
    public string? RemovedReason { get; set; }
}

public sealed class Retirement : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public Guid? PublicationId { get; set; }
    public Guid VersionId { get; set; }
    public string Kind { get; set; } = "retire";
    public string Reason { get; set; } = "";
    public DateOnly EffectiveOn { get; set; }
    public Guid? RequestedBy { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public DateTimeOffset UndoUntil { get; set; }
    public DateTimeOffset? UndoneAt { get; set; }
    public DateTimeOffset? CommittedAt { get; set; }
    public DateTimeOffset? RetiredAt { get; set; }
    public int Affected { get; set; }

    /// <summary>pending (undo still possible), scheduled (committed, waiting for its effective day), retired, undone.</summary>
    public string State => UndoneAt is not null ? "undone" : RetiredAt is not null ? "retired" : CommittedAt is not null ? "scheduled" : "pending";
}

public sealed class PublicLink : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public string Slug { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
