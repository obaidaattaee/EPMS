using Epms.Kernel.Audit;
using Epms.Kernel.Events;
using Epms.Kernel.Tenancy;
using Epms.Modules.Iam.Domain;
using Epms.Modules.Iam.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Iam.Application;

internal static class Invitations
{
    /// <summary>Names split for the identity provider, the tenant's default language, and whether the policy asks local users for TOTP.</summary>
    public static async Task<InviteIdentity> BuildAsync(IamDbContext db, User user, ITenantContext tenant, CancellationToken ct)
    {
        var name = user.NameEn.Trim();
        var space = name.IndexOf(' ');
        var (first, last) = space > 0 ? (name[..space], name[(space + 1)..].Trim()) : (name, "");
        var mfa = await db.SecurityPolicies.AsNoTracking().Select(p => (bool?)p.MfaRequiredLocal).FirstOrDefaultAsync(ct) ?? new SecurityPolicy().MfaRequiredLocal;
        return new InviteIdentity(user.Email, first, last, tenant.Tenant?.DefaultLanguage ?? "en", mfa);
    }
}

/// <summary>
/// Sends the set-up e-mail to one imported local user ("Send invitations" ticked in the import). One job per user after the
/// chunk commits, so a Keycloak outage only delays invitations (Hangfire retries) and never rolls back imported users.
/// </summary>
public sealed class InvitationJob(IamDbContext db, IIdentityAdmin identity, ITenantContext tenant, IAuditWriter audit,
    Epms.Kernel.Data.IUnitOfWork uow) : ITenantJob
{
    public sealed record Args(Guid UserId);

    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var id = context.ArgsAs<Args>()!.UserId;
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct);
        // Only people still waiting for their first sign-in; anyone active, suspended or SSO-only needs nothing.
        if (user is null || user.Status != UserStatus.Invited || user.AuthSource != AuthSource.Local) return;
        await identity.InviteAsync(await Invitations.BuildAsync(db, user, tenant, ct), ct);
        await uow.ExecuteAsync(c =>
        {
            audit.Record("iam.user.invitation_sent", "iam.user", user.Id.ToString(), after: new { source = "import" });
            return Task.CompletedTask;
        }, ct);
    }
}
