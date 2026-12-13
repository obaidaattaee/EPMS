using Epms.Kernel.Data;
using Epms.Modules.Rev.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Rev.Infrastructure;

public sealed class RevDbContext(DbContextOptions<RevDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "rev";

    public DbSet<ReviewSchedule> Schedules => Set<ReviewSchedule>();
    public DbSet<ReviewCycle> Cycles => Set<ReviewCycle>();
    public DbSet<ReminderLog> Reminders => Set<ReminderLog>();
    public DbSet<OwnershipTransfer> Transfers => Set<OwnershipTransfer>();
    public DbSet<TypeRule> TypeRules => Set<TypeRule>();
    public DbSet<RetentionPolicySnapshot> Snapshots => Set<RetentionPolicySnapshot>();
    public DbSet<LegalHold> Holds => Set<LegalHold>();
    public DbSet<RetentionAction> Actions => Set<RetentionAction>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<ReviewSchedule>(e => { e.ToTable("review_schedule"); e.HasKey(x => new { x.TenantId, x.DocumentId }); });
        b.Entity<ReviewCycle>(e => { e.ToTable("review_cycle"); e.HasKey(x => x.Id); e.Property(x => x.Version).IsConcurrencyToken(); });
        b.Entity<ReminderLog>(e =>
        {
            e.ToTable("reminder_log"); e.HasKey(x => new { x.TenantId, x.IdempotencyKey });
            // Lets EF insert a new cycle before its log rows in one SaveChanges.
            e.HasOne<ReviewCycle>().WithMany().HasForeignKey(x => x.CycleId);
        });
        b.Entity<OwnershipTransfer>(e => { e.ToTable("ownership_transfer"); e.HasKey(x => x.Id); });
        b.Entity<TypeRule>(e => { e.ToTable("type_rule"); e.HasKey(x => new { x.TenantId, x.TypeCode }); });
        b.Entity<RetentionPolicySnapshot>(e => { e.ToTable("retention_policy_snapshot"); e.HasKey(x => x.Id); });
        b.Entity<LegalHold>(e => { e.ToTable("legal_hold"); e.HasKey(x => x.Id); e.Ignore(x => x.Active); });
        b.Entity<RetentionAction>(e => { e.ToTable("retention_action"); e.HasKey(x => x.Id); });
    }
}
