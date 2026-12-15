using Epms.Kernel.Data;
using Epms.Modules.Rpt.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Rpt.Infrastructure;

public sealed class RptDbContext(DbContextOptions<RptDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "rpt";

    public DbSet<FactDocument> Documents => Set<FactDocument>();
    public DbSet<FactAttestation> Attestations => Set<FactAttestation>();
    public DbSet<FactWorkflowInstance> Instances => Set<FactWorkflowInstance>();
    public DbSet<FactWorkflowStep> Steps => Set<FactWorkflowStep>();
    public DbSet<FactReviewCycle> ReviewCycles => Set<FactReviewCycle>();
    public DbSet<FactSession> Sessions => Set<FactSession>();
    public DbSet<ActivityHour> ActivityHours => Set<ActivityHour>();
    public DbSet<ActivityItem> Feed => Set<ActivityItem>();
    public DbSet<MetricMonth> Metrics => Set<MetricMonth>();
    public DbSet<IndexWeightsRow> Weights => Set<IndexWeightsRow>();
    public DbSet<SavedReport> Reports => Set<SavedReport>();
    public DbSet<ReportSchedule> Schedules => Set<ReportSchedule>();
    public DbSet<ScheduleRun> Runs => Set<ScheduleRun>();
    public DbSet<ExportJob> Exports => Set<ExportJob>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<FactDocument>(e => { e.ToTable("fact_document"); e.HasKey(x => x.DocumentId); });
        b.Entity<FactAttestation>(e => { e.ToTable("fact_attestation"); e.HasKey(x => x.AttestationId); });
        b.Entity<FactWorkflowInstance>(e => { e.ToTable("fact_workflow_instance"); e.HasKey(x => x.InstanceId); });
        b.Entity<FactWorkflowStep>(e => { e.ToTable("fact_workflow_step"); e.HasKey(x => x.TaskId); });
        b.Entity<FactReviewCycle>(e => { e.ToTable("fact_review_cycle"); e.HasKey(x => x.CycleId); });
        b.Entity<FactSession>(e => { e.ToTable("fact_session"); e.HasKey(x => x.SessionId); });
        b.Entity<ActivityHour>(e => { e.ToTable("fact_activity_hour"); e.HasKey(x => new { x.TenantId, x.Day, x.Hour }); });
        b.Entity<ActivityItem>(e => { e.ToTable("activity_feed"); e.HasKey(x => x.Id); });
        b.Entity<MetricMonth>(e => { e.ToTable("metric_month"); e.HasKey(x => new { x.TenantId, x.Metric, x.Key, x.Month }); });
        b.Entity<IndexWeightsRow>(e => { e.ToTable("index_weights"); e.HasKey(x => x.TenantId); });
        b.Entity<SavedReport>(e => { e.ToTable("saved_report"); e.HasKey(x => x.Id); e.Property(x => x.Filters).HasColumnType("jsonb"); });
        b.Entity<ReportSchedule>(e => { e.ToTable("schedule"); e.HasKey(x => x.Id); });
        b.Entity<ScheduleRun>(e => { e.ToTable("schedule_run"); e.HasKey(x => new { x.ScheduleId, x.RunWindow, x.RecipientId }); });
        b.Entity<ExportJob>(e => { e.ToTable("export_job"); e.HasKey(x => x.Id); e.Property(x => x.Params).HasColumnType("jsonb"); });
    }
}
