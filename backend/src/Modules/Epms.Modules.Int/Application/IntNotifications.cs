using Epms.Modules.Notifications.Contracts;

namespace Epms.Modules.Int.Application;

/// <summary>
/// Security notices of the integration hub (system category: always e-mail and in-app): a chat account was linked, an app was authorised
/// on the person's behalf. Both open the profile, where chat links can be removed.
/// </summary>
internal static class IntNotifications
{
    public const string ChatLinked = "integration.chat_linked", AppAuthorized = "integration.app_authorized", ProfileObject = "int_profile";

    public static void Register()
    {
        string[] both = [NotificationChannels.Email, NotificationChannels.InApp];
        NotificationEventCatalog.Register(new NotificationEventDefinition(ChatLinked, NotificationCategories.System, both,
            [.. NotificationEventCatalog.Common, "platform", "chat.name"], "message-square", "t-violet", "M20"));
        NotificationEventCatalog.Register(new NotificationEventDefinition(AppAuthorized, NotificationCategories.System, both,
            [.. NotificationEventCatalog.Common, "client.name", "scopes"], "key-square", "t-violet", "M20"));
    }
}

/// <summary>The deep link of the notices: the person's own profile (Chat apps card). No title to protect.</summary>
internal sealed class ProfileObjectSource : INotificationObjectSource
{
    public string ObjectType => IntNotifications.ProfileObject;
    public Task<NotificationObjectInfo?> GetAsync(string id, CancellationToken ct) =>
        Task.FromResult<NotificationObjectInfo?>(new NotificationObjectInfo("Profile", "الملف الشخصي", new Dictionary<string, string>()));
    public Task<bool> CanSeeTitleAsync(Guid userId, string id, CancellationToken ct) => Task.FromResult(userId.ToString() == id);
    public string Path(string id, string? action) => "/profile";
}
