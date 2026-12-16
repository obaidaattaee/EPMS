using Epms.Kernel.Security;

namespace Epms.Modules.Int.Application;

/// <summary>
/// Accounts provisioning sources (SCIM, HR, directories) must never change: local (password) accounts and anyone holding an administrative
/// key. A compromised or mistaken feed then can't rename, move, deactivate or take over an administrator (security review).
/// </summary>
internal sealed class ProtectedAccounts(IPrincipalResolver principals)
{
    public static readonly string[] PrivilegedKeys =
        ["config.org", "integrations.manage", "users.manage", "users.import", "roles.manage", "security.manage", "sod.policy.manage", "operator_access.approve"];

    public async Task<bool> IsProtectedAsync(Guid userId, CancellationToken ct)
    {
        var p = await principals.ResolveAsync(new PrincipalRef(PrincipalRefKind.UserId, userId.ToString()), ct);
        return p is not null && (p.AuthSource == "local" || PrivilegedKeys.Any(p.Permissions.ContainsKey));
    }
}
