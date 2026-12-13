using Epms.Kernel.Data;
using Epms.Modules.Att.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Att.Infrastructure;

public sealed class AttDbContext(DbContextOptions<AttDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "att";

    public DbSet<Attestation> Attestations => Set<Attestation>();
    public DbSet<ReadProgress> Progress => Set<ReadProgress>();
    public DbSet<Campaign> Campaigns => Set<Campaign>();
    public DbSet<CampaignItem> CampaignItems => Set<CampaignItem>();
    public DbSet<ReminderLog> Reminders => Set<ReminderLog>();
    public DbSet<DisciplinarySetting> DisciplinarySettings => Set<DisciplinarySetting>();
    public DbSet<DisciplinaryCase> DisciplinaryCases => Set<DisciplinaryCase>();
    public DbSet<StatementTemplate> Statements => Set<StatementTemplate>();
    public DbSet<QuizResult> QuizResults => Set<QuizResult>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<Campaign>(e => { e.ToTable("campaign"); e.HasKey(x => x.Id); e.Property(x => x.Audience).HasColumnType("jsonb"); e.Property(x => x.Version).IsConcurrencyToken(); });
        b.Entity<CampaignItem>(e => { e.ToTable("campaign_item"); e.HasKey(x => new { x.CampaignId, x.DocumentId }); e.HasOne<Campaign>().WithMany().HasForeignKey(x => x.CampaignId); });
        b.Entity<Attestation>(e =>
        {
            e.ToTable("attestation"); e.HasKey(x => x.Id);
            e.Property(x => x.Ip).HasColumnType("inet");
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasOne<Campaign>().WithMany().HasForeignKey(x => x.CampaignId);
        });
        b.Entity<ReadProgress>(e => { e.ToTable("read_progress"); e.HasKey(x => x.AttestationId); e.HasOne<Attestation>().WithMany().HasForeignKey(x => x.AttestationId); });
        b.Entity<ReminderLog>(e =>
        {
            e.ToTable("reminder_log");
            e.HasKey(x => new { x.AttestationId, x.Kind, x.Seq, x.SentAt });
            e.HasOne<Attestation>().WithMany().HasForeignKey(x => x.AttestationId);
        });
        b.Entity<DisciplinarySetting>(e => { e.ToTable("disciplinary_setting"); e.HasKey(x => new { x.TenantId, x.TypeCode }); e.Property(x => x.Version).IsConcurrencyToken(); });
        b.Entity<DisciplinaryCase>(e => { e.ToTable("disciplinary_case"); e.HasKey(x => x.Id); e.HasOne<Attestation>().WithMany().HasForeignKey(x => x.AttestationId); });
        b.Entity<StatementTemplate>(e => { e.ToTable("statement_template"); e.HasKey(x => new { x.TenantId, x.TypeCode }); });
        b.Entity<QuizResult>(e => { e.ToTable("quiz_result"); e.HasKey(x => x.Id); });
    }
}
