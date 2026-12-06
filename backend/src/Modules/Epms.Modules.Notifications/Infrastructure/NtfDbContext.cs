using Epms.Kernel.Data;
using Epms.Modules.Notifications.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Notifications.Infrastructure;

public sealed class NtfDbContext(DbContextOptions<NtfDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "ntf";

    public DbSet<EventTypeRow> EventTypes => Set<EventTypeRow>();
    public DbSet<Template> Templates => Set<Template>();
    public DbSet<Preference> Preferences => Set<Preference>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<Delivery> Deliveries => Set<Delivery>();
    public DbSet<DigestBatch> DigestBatches => Set<DigestBatch>();
    public DbSet<SenderDomain> SenderDomains => Set<SenderDomain>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<EventTypeRow>(e =>
        {
            e.ToTable("event_type");
            e.HasKey(x => x.Key);
            e.Property(x => x.Placeholders).HasColumnType("jsonb");
        });
        b.Entity<Template>(e => { e.ToTable("template"); e.HasKey(x => x.Id); });
        b.Entity<Preference>(e => { e.ToTable("preference"); e.HasKey(x => new { x.TenantId, x.UserId, x.Category, x.Channel }); });
        b.Entity<Notification>(e => { e.ToTable("notification"); e.HasKey(x => x.Id); e.Property(x => x.Data).HasColumnType("jsonb"); });
        b.Entity<Delivery>(e =>
        {
            e.ToTable("delivery"); e.HasKey(x => x.Id);
            // Declared so EF orders inserts (notification and batch before their deliveries).
            e.HasOne<Notification>().WithMany().HasForeignKey(x => x.NotificationId);
            e.HasOne<DigestBatch>().WithMany().HasForeignKey(x => x.DigestBatchId);
        });
        b.Entity<DigestBatch>(e => { e.ToTable("digest_batch"); e.HasKey(x => x.Id); });
        b.Entity<SenderDomain>(e => { e.ToTable("sender_domain"); e.HasKey(x => x.TenantId); });
    }
}
