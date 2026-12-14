using Epms.Kernel.Data;
using Epms.Modules.Exc.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Exc.Infrastructure;

public sealed class ExcDbContext(DbContextOptions<ExcDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "exc";

    public DbSet<ExceptionRecord> Exceptions => Set<ExceptionRecord>();
    public DbSet<ExceptionClause> Clauses => Set<ExceptionClause>();
    public DbSet<ExceptionAttachment> Attachments => Set<ExceptionAttachment>();
    public DbSet<ExceptionEvent> Events => Set<ExceptionEvent>();
    public DbSet<ReminderLog> Reminders => Set<ReminderLog>();
    public DbSet<RoutingRule> RoutingRules => Set<RoutingRule>();
    public DbSet<ExcSettings> Settings => Set<ExcSettings>();
    public DbSet<MonthlySnapshot> Snapshots => Set<MonthlySnapshot>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<ExceptionRecord>(e =>
        {
            e.ToTable("exception"); e.HasKey(x => x.Id);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.RiskScore).HasComputedColumnSql("likelihood * impact", stored: true);
            e.Property(x => x.RiskLevel).HasComputedColumnSql("risk_level", stored: true);
            e.Ignore(x => x.Score); e.Ignore(x => x.Level);
        });
        b.Entity<ExceptionClause>(e => { e.ToTable("exception_clause"); e.HasKey(x => new { x.ExceptionId, x.StableKey }); });
        b.Entity<ExceptionAttachment>(e => { e.ToTable("exception_attachment"); e.HasKey(x => new { x.ExceptionId, x.FileId }); });
        b.Entity<ExceptionEvent>(e => { e.ToTable("exception_event"); e.HasKey(x => x.Id); e.Property(x => x.Data).HasColumnType("jsonb"); });
        b.Entity<ReminderLog>(e => { e.ToTable("reminder_log"); e.HasKey(x => new { x.ExceptionId, x.DaysBefore }); });
        b.Entity<RoutingRule>(e => { e.ToTable("routing_rule"); e.HasKey(x => x.Id); });
        b.Entity<ExcSettings>(e => { e.ToTable("settings"); e.HasKey(x => x.TenantId); });
        b.Entity<MonthlySnapshot>(e => { e.ToTable("monthly_snapshot"); e.HasKey(x => new { x.TenantId, x.Month }); });
    }
}
