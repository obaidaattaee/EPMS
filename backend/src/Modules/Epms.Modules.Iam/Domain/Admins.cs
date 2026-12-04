namespace Epms.Modules.Iam.Domain;

/// <summary>Last-admin protection (M01 §5.2): someone active must keep both roles.manage and users.manage.</summary>
public static class LastAdminGuard
{
    public const string RolesManage = "roles.manage";
    public const string UsersManage = "users.manage";

    public static bool IsAdmin(IReadOnlyDictionary<string, IReadOnlySet<string>> effective) =>
        effective.ContainsKey(RolesManage) && effective.ContainsKey(UsersManage);

    /// <summary>True when, after the change, at least one active user is still an admin.</summary>
    public static bool StillHasAdmin(IEnumerable<IReadOnlyDictionary<string, IReadOnlySet<string>>> activeUsersAfterChange) =>
        activeUsersAfterChange.Any(IsAdmin);
}

/// <summary>Concurrent-session limit: which sessions to revoke when a new one starts.</summary>
public static class SessionLimit
{
    public static IReadOnlyList<Guid> ToEvict(IEnumerable<(Guid Id, DateTimeOffset CreatedAt)> activeIncludingNew, int max) =>
        activeIncludingNew.OrderByDescending(s => s.CreatedAt).Skip(max).Select(s => s.Id).ToList();
}
