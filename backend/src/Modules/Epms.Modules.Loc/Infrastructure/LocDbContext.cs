using Epms.Kernel.Data;
using Epms.Modules.Loc.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Loc.Infrastructure;

public sealed class LocDbContext(DbContextOptions<LocDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "loc";

    public DbSet<Translation> Translations => Set<Translation>();
    public DbSet<ClauseSync> Clauses => Set<ClauseSync>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<Translation>(e =>
        {
            e.ToTable("translation");
            e.HasKey(x => x.Id);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasMany(x => x.Clauses).WithOne().HasForeignKey(x => x.TranslationId);
        });
        b.Entity<ClauseSync>(e =>
        {
            e.ToTable("clause_sync");
            e.HasKey(x => new { x.TranslationId, x.StableKey });
            e.Ignore(x => x.Flagged);
        });
    }
}
