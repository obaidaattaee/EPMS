using Epms.Kernel.Data;
using Epms.Modules.Versions.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Versions.Infrastructure;

public sealed class VerDbContext(DbContextOptions<VerDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "ver";

    public DbSet<DocumentVersion> Versions => Set<DocumentVersion>();
    public DbSet<DiffCacheEntry> DiffCache => Set<DiffCacheEntry>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<DocumentVersion>(e =>
        {
            e.ToTable("document_version");
            e.HasKey(x => x.Id);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Ignore(x => x.DisplayLabel);
        });
        b.Entity<DiffCacheEntry>(e =>
        {
            e.ToTable("diff_cache");
            e.HasKey(x => new { x.TenantId, x.AId, x.BId, x.Language });
            e.Property(x => x.Payload).HasColumnType("jsonb");
        });
    }
}
