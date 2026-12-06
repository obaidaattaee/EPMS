using Epms.Kernel.Data;
using Epms.Modules.Versions.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Versions.Infrastructure;

public sealed class VerDbContext(DbContextOptions<VerDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "ver";

    public DbSet<DocumentVersion> Versions => Set<DocumentVersion>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<DocumentVersion>(e =>
        {
            e.ToTable("document_version");
            e.HasKey(x => x.Id);
            e.Property(x => x.Version).IsConcurrencyToken();
        });
    }
}
