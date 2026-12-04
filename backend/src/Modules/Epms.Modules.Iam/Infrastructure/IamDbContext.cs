using Epms.Kernel.Data;
using Epms.Modules.Iam.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Iam.Infrastructure;

public sealed class IamDbContext(DbContextOptions<IamDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "iam";

    public DbSet<User> Users => Set<User>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<SodPolicy> SodPolicies => Set<SodPolicy>();
    public DbSet<SecurityPolicy> SecurityPolicies => Set<SecurityPolicy>();
    public DbSet<UserSession> Sessions => Set<UserSession>();
    public DbSet<IdpConnection> Idps => Set<IdpConnection>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<User>(e =>
        {
            e.ToTable("user");
            e.HasKey(x => x.Id);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Ignore(x => x.IsExternal);
            e.HasMany(x => x.Roles).WithOne().HasForeignKey(x => x.UserId);
        });
        b.Entity<UserRole>(e =>
        {
            e.ToTable("user_role");
            e.HasKey(x => new { x.UserId, x.RoleId });
        });
        b.Entity<Role>(e =>
        {
            e.ToTable("role");
            e.HasKey(x => x.Id);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Ignore(x => x.Grants);
            e.HasMany(x => x.Permissions).WithOne().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<RolePermission>(e =>
        {
            e.ToTable("role_permission");
            e.HasKey(x => new { x.RoleId, x.PermissionKey });
        });
        b.Entity<SodPolicy>(e => { e.ToTable("sod_policy"); e.HasKey(x => x.TenantId); e.Property(x => x.Version).IsConcurrencyToken(); });
        b.Entity<SecurityPolicy>(e =>
        {
            e.ToTable("security_policy");
            e.HasKey(x => x.TenantId);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.IpAllowlist).HasColumnType("cidr[]");
        });
        b.Entity<UserSession>(e => { e.ToTable("session"); e.HasKey(x => x.Id); e.Ignore(x => x.Active); });
        b.Entity<IdpConnection>(e =>
        {
            e.ToTable("idp_connection");
            e.HasKey(x => x.Id);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.AttributeMapping).HasColumnType("jsonb");
            e.Property(x => x.GroupRoleMappings).HasColumnType("jsonb");
        });
    }
}
