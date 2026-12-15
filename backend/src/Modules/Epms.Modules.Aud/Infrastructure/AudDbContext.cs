using Epms.Kernel.Data;
using Epms.Modules.Aud.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Aud.Infrastructure;

public sealed class AudDbContext(DbContextOptions<AudDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "aud";

    public DbSet<ChainStatus> Chain => Set<ChainStatus>();
    public DbSet<AnchorRow> Anchors => Set<AnchorRow>();
    public DbSet<ExportLog> Exports => Set<ExportLog>();
    public DbSet<EvidencePack> Packs => Set<EvidencePack>();
    public DbSet<ElevatedAccess> Grants => Set<ElevatedAccess>();
    public DbSet<SavedAuditView> Views => Set<SavedAuditView>();
    public DbSet<AudSettings> Settings => Set<AudSettings>();
    public DbSet<SigningKeyRow> Keys => Set<SigningKeyRow>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<ChainStatus>(e => { e.ToTable("chain_status"); e.HasKey(x => x.TenantId); });
        b.Entity<AnchorRow>(e => { e.ToTable("anchor"); e.HasKey(x => new { x.TenantId, x.Date }); });
        b.Entity<ExportLog>(e => { e.ToTable("export_log"); e.HasKey(x => x.Id); e.Property(x => x.Params).HasColumnType("jsonb"); });
        b.Entity<EvidencePack>(e => { e.ToTable("evidence_pack"); e.HasKey(x => x.Id); });
        b.Entity<ElevatedAccess>(e => { e.ToTable("elevated_access"); e.HasKey(x => x.Id); });
        b.Entity<SavedAuditView>(e => { e.ToTable("saved_audit_view"); e.HasKey(x => x.Id); e.Property(x => x.Filters).HasColumnType("jsonb"); });
        b.Entity<AudSettings>(e => { e.ToTable("settings"); e.HasKey(x => x.TenantId); });
        b.Entity<SigningKeyRow>(e => { e.ToTable("signing_key"); e.HasKey(x => x.Id); });
    }
}
