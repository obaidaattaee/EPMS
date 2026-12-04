using Epms.Kernel.Events;

namespace Epms.Modules.Sample.Contracts;

/// <summary>The only folder other modules may reference.</summary>
[IntegrationEvent("Sample.ItemCreated")]
public sealed record ItemCreated(Guid ItemId, string Code) : IntegrationEvent;

public sealed record ItemDto(Guid Id, string Code, string Name, string? Description, Guid? FileId, long Version,
    string? CreatedBy, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record CreateItemRequest(string Code, string Name, string? Description, Guid? FileId);
public sealed record UpdateItemRequest(string Name, string? Description);

public static class SamplePermissions
{
    /// <summary>The sample module reuses the self-service key: any signed-in user may use it in dev.</summary>
    public const string Use = Epms.Kernel.Security.KernelPermissions.SelfService;
    public const string Import = Epms.Kernel.Security.KernelPermissions.ImportRun;
}
