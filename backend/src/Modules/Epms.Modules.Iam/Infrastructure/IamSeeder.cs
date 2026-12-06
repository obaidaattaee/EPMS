using System.Text.Json;
using System.Text.Json.Serialization;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Application;
using Epms.Modules.Iam.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Iam.Infrastructure;

/// <summary>
/// Idempotent per-tenant seed: roles copied from the SRS §10 templates, default SoD and security policies, and users.
/// "nour" gets the demo organization (Seed/nour-users.json); other tenants get the ten dev identities so dev headers work.
/// </summary>
internal static class IamSeeder
{
    private sealed record SeedFile(List<SeedUser> Users);
    private sealed record SeedUnit(string Code, string En, string Ar);
    private sealed record SeedUser(string Handle, string NameEn, string NameAr, string? TitleEn, string? TitleAr, string Email, SeedUnit? Unit,
        string? Manager, List<string> Roles, string Source, string Status, string EmploymentType, int? LastActiveDays, int? DeactivatedDaysAgo);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { NumberHandling = JsonNumberHandling.AllowReadingFromString };

    public static async Task SeedAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        var db = sp.GetRequiredService<IamDbContext>();
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var audit = sp.GetRequiredService<IAuditWriter>();
        var templates = sp.GetRequiredService<TemplateData>();
        var now = sp.GetRequiredService<IClock>().UtcNow;

        await uow.ExecuteAsync(async c =>
        {
            // Roles: add missing templates (new templates appear on the next seed; edited roles are left alone).
            var have = await db.Roles.Select(r => r.TemplateKey).Where(k => k != null).ToListAsync(c);
            foreach (var (key, grants) in templates.Templates.Where(t => !have.Contains(t.Key)))
            {
                var meta = templates.Metas[key];
                var role = Role.Create(key, meta.NameEn, meta.NameAr, meta.DescriptionEn, meta.DescriptionAr, grants, now, key, templates.Version,
                    sortOrder: meta.Order);
                db.Roles.Add(role);
                audit.Record("iam.role.seeded", "iam.role", role.Id.ToString(), after: new { role.Key, templates.Version });
            }
            if (!await db.SodPolicies.AnyAsync(c)) db.SodPolicies.Add(new SodPolicy());
            if (!await db.SecurityPolicies.AnyAsync(c)) db.SecurityPolicies.Add(new SecurityPolicy());
            // Demo tenant: the "Okta (test)" OIDC IdP brokered by the dev Keycloak realm (deploy/keycloak/realms).
            if (tenant.Slug == "nour" && !await db.Idps.AnyAsync(c))
                db.Idps.Add(new IdpConnection
                {
                    Id = Guid.CreateVersion7(), Kind = "oidc", DisplayName = "Okta (test)", KeycloakAlias = "okta-test", Status = "active",
                    MetadataUrl = "http://localhost:8081/realms/okta-test/.well-known/openid-configuration", CreatedAt = now, UpdatedAt = now,
                });
            await db.SaveChangesAsync(c);

            if (await db.Users.AnyAsync(c)) return;
            var users = tenant.Slug == "nour" ? LoadNour() : DevUsers(sp.GetRequiredService<RoleTemplates>(), templates, tenant.Slug);
            var roles = await db.Roles.Where(r => r.TemplateKey != null).ToDictionaryAsync(r => r.TemplateKey!, r => r.Id, c);
            var byHandle = new Dictionary<string, User>();
            foreach (var s in users)
            {
                var u = User.Create(s.Email, s.NameEn, s.NameAr, s.Source, s.Status, s.EmploymentType, now, s.Handle);
                if (s.Unit is { } unit) u.SetOrgUnit(null, unit.Code, unit.En, unit.Ar);
                u.SetJobTitle(s.TitleEn, s.TitleAr);
                u.SetSeedTimes(s.LastActiveDays is { } d && s.Status != UserStatus.Invited ? now.AddDays(-d).AddMinutes(-Hash(s.Handle) % 600) : null,
                    s.DeactivatedDaysAgo is { } dd ? now.AddDays(-dd) : null);
                // Deterministic MFA coverage: local accounts always enrolled; about nine in ten of the rest.
                u.MarkMfa(s.Source == AuthSource.Local || s.Status == UserStatus.Active && Hash(s.Handle) % 10 != 0);
                // M06 §11: Sara reads in Arabic, for the reader-language demo (everyone else keeps English).
                if (tenant.Slug == "nour" && s.Handle == "u01") u.SetPreferences("ar", null, null, now);
                foreach (var rk in s.Roles.Distinct())
                    if (roles.TryGetValue(rk, out var rid))
                        u.Roles.Add(new UserRole { UserId = u.Id, RoleId = rid, GrantedAt = now, GrantedBy = "system:seed", Source = "seed" });
                byHandle[s.Handle] = u;
                db.Users.Add(u);
            }
            foreach (var s in users.Where(s => s.Manager is not null))
                if (byHandle.TryGetValue(s.Manager!, out var m)) byHandle[s.Handle].SetManager(m.Id);
            audit.Record("iam.user.seeded", "iam.user", "bulk", after: new { count = users.Count, tenant = tenant.Slug });
        }, ct);
        await sp.GetRequiredService<IamCache>().BumpAsync(ct);
    }

    private static List<SeedUser> LoadNour()
    {
        using var s = typeof(IamSeeder).Assembly.GetManifestResourceStream("Epms.Modules.Iam.Seed.nour-users.json")!;
        return JsonSerializer.Deserialize<SeedFile>(s, Json)!.Users;
    }

    private static List<SeedUser> DevUsers(RoleTemplates t, TemplateData data, string slug) => t.DevIdentities.Select(d => new SeedUser(d.Id, d.NameEn, d.NameAr,
        null, null, $"{d.Id}@{slug}.example", null, null, [.. d.Roles], AuthSource.Local, UserStatus.Active,
        d.Roles.Contains(data.ExternalTemplate) ? EmploymentTypes.External : EmploymentTypes.Employee, 0, null)).ToList();

    private static int Hash(string s) { var h = 17; foreach (var ch in s) h = h * 31 + ch; return Math.Abs(h); }
}
