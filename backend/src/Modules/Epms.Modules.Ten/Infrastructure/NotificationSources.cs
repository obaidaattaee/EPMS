using Epms.Modules.Notifications.Contracts;

namespace Epms.Modules.Ten.Infrastructure;

/// <summary>TEN-09 notifications open Security › Operator access. The title is generic (no operator detail in the subject line).</summary>
internal sealed class OperatorAccessObjectSource : INotificationObjectSource
{
    public string ObjectType => "operator_access";
    public Task<NotificationObjectInfo?> GetAsync(string id, CancellationToken ct) =>
        Task.FromResult<NotificationObjectInfo?>(new NotificationObjectInfo("Operator access request", "طلب وصول من المشغّل", new Dictionary<string, string>()));
    public Task<bool> CanSeeTitleAsync(Guid userId, string id, CancellationToken ct) => Task.FromResult(true);
    public string Path(string id, string? action) => "/security?section=op";
}

/// <summary>TEN-05 quota notifications open the subscription page.</summary>
internal sealed class SubscriptionObjectSource : INotificationObjectSource
{
    public string ObjectType => "subscription";
    public Task<NotificationObjectInfo?> GetAsync(string id, CancellationToken ct) =>
        Task.FromResult<NotificationObjectInfo?>(new NotificationObjectInfo("Subscription", "الاشتراك", new Dictionary<string, string>()));
    public Task<bool> CanSeeTitleAsync(Guid userId, string id, CancellationToken ct) => Task.FromResult(true);
    public string Path(string id, string? action) => "/subscription";
}
