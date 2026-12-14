using Epms.Kernel.Data;
using Epms.Modules.Cmp.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Cmp.Infrastructure;

public sealed class CmpDbContext(DbContextOptions<CmpDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "cmp";

    public DbSet<Framework> Frameworks => Set<Framework>();
    public DbSet<FrameworkDomain> Domains => Set<FrameworkDomain>();
    public DbSet<Control> Controls => Set<Control>();
    public DbSet<Mapping> Mappings => Set<Mapping>();
    public DbSet<Equivalence> Equivalences => Set<Equivalence>();
    public DbSet<ImportJob> ImportJobs => Set<ImportJob>();
    public DbSet<FrameworkChange> Changes => Set<FrameworkChange>();
    public DbSet<MappingSuggestion> Suggestions => Set<MappingSuggestion>();
    public DbSet<CoverageSnapshot> Snapshots => Set<CoverageSnapshot>();
    public DbSet<CmpSettings> Settings => Set<CmpSettings>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<Framework>(e => { e.ToTable("framework"); e.HasKey(x => x.Id); e.Property(x => x.RowVersion).IsConcurrencyToken(); });
        b.Entity<FrameworkDomain>(e => { e.ToTable("domain"); e.HasKey(x => x.Id); });
        b.Entity<Control>(e => { e.ToTable("control"); e.HasKey(x => x.Id); e.Property(x => x.RowVersion).IsConcurrencyToken(); });
        b.Entity<Mapping>(e => { e.ToTable("mapping"); e.HasKey(x => x.Id); });
        b.Entity<Equivalence>(e => { e.ToTable("equivalence"); e.HasKey(x => x.Id); });
        b.Entity<ImportJob>(e =>
        {
            e.ToTable("import_job"); e.HasKey(x => x.Id);
            e.Property(x => x.ColumnMap).HasColumnType("jsonb"); e.Property(x => x.Report).HasColumnType("jsonb");
        });
        b.Entity<FrameworkChange>(e => { e.ToTable("framework_change"); e.HasKey(x => x.Id); e.Property(x => x.Diff).HasColumnType("jsonb"); });
        b.Entity<MappingSuggestion>(e => { e.ToTable("mapping_suggestion"); e.HasKey(x => x.Id); e.Property(x => x.Confidence).HasPrecision(5, 2); });
        b.Entity<CoverageSnapshot>(e =>
        {
            e.ToTable("coverage_snapshot"); e.HasKey(x => new { x.TenantId, x.FrameworkId, x.Date });
            e.Property(x => x.ByDomain).HasColumnType("jsonb");
        });
        b.Entity<CmpSettings>(e => { e.ToTable("settings"); e.HasKey(x => x.TenantId); });

        // Relationships without navigations, so EF orders inserts and deletes like the database's foreign keys.
        b.Entity<Framework>().HasOne<Framework>().WithMany().HasForeignKey(x => x.PredecessorId).OnDelete(DeleteBehavior.NoAction);
        b.Entity<Framework>().HasOne<Framework>().WithMany().HasForeignKey(x => x.SupersededById).OnDelete(DeleteBehavior.NoAction);
        b.Entity<FrameworkDomain>().HasOne<Framework>().WithMany().HasForeignKey(x => x.FrameworkId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<Control>().HasOne<Framework>().WithMany().HasForeignKey(x => x.FrameworkId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<Control>().HasOne<FrameworkDomain>().WithMany().HasForeignKey(x => x.DomainId).OnDelete(DeleteBehavior.NoAction);
        b.Entity<Mapping>().HasOne<Control>().WithMany().HasForeignKey(x => x.ControlId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<Equivalence>().HasOne<Control>().WithMany().HasForeignKey(x => x.ControlA).OnDelete(DeleteBehavior.Cascade);
        b.Entity<Equivalence>().HasOne<Control>().WithMany().HasForeignKey(x => x.ControlB).OnDelete(DeleteBehavior.Cascade);
        b.Entity<FrameworkChange>().HasOne<Framework>().WithMany().HasForeignKey(x => x.FrameworkId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<FrameworkChange>().HasOne<Framework>().WithMany().HasForeignKey(x => x.PredecessorId).OnDelete(DeleteBehavior.NoAction);
        b.Entity<MappingSuggestion>().HasOne<Control>().WithMany().HasForeignKey(x => x.ControlId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<CoverageSnapshot>().HasOne<Framework>().WithMany().HasForeignKey(x => x.FrameworkId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ImportJob>().HasOne<Framework>().WithMany().HasForeignKey(x => x.TargetFrameworkId).OnDelete(DeleteBehavior.NoAction);
        b.Entity<ImportJob>().HasOne<Framework>().WithMany().HasForeignKey(x => x.ResultFrameworkId).OnDelete(DeleteBehavior.NoAction);
    }
}
