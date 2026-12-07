using Epms.Kernel.Data;
using Epms.Modules.Workflow.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Workflow.Infrastructure;

public sealed class WfDbContext(DbContextOptions<WfDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "wf";

    public DbSet<WfTemplate> Templates => Set<WfTemplate>();
    public DbSet<TemplateVersion> TemplateVersions => Set<TemplateVersion>();
    public DbSet<Instance> Instances => Set<Instance>();
    public DbSet<StepRun> StepRuns => Set<StepRun>();
    public DbSet<WfTask> Tasks => Set<WfTask>();
    public DbSet<WfComment> Comments => Set<WfComment>();
    public DbSet<Delegation> Delegations => Set<Delegation>();
    public DbSet<AdminAction> AdminActions => Set<AdminAction>();
    public DbSet<SlaMark> SlaMarks => Set<SlaMark>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<WfTemplate>(e =>
        {
            e.ToTable("template"); e.HasKey(x => x.Id);
            e.Property(x => x.DraftGraph).HasColumnType("jsonb");
            e.Property(x => x.DraftSelector).HasColumnType("jsonb");
            e.Property(x => x.DraftFastTrackExec).HasColumnType("jsonb");
        });
        b.Entity<TemplateVersion>(e =>
        {
            e.ToTable("template_version"); e.HasKey(x => x.Id);
            e.Property(x => x.Graph).HasColumnType("jsonb");
            e.Property(x => x.Selector).HasColumnType("jsonb");
            e.Property(x => x.FastTrackExec).HasColumnType("jsonb");
            e.HasOne<WfTemplate>().WithMany().HasForeignKey(x => x.TemplateId);
        });
        b.Entity<Instance>(e =>
        {
            e.ToTable("instance"); e.HasKey(x => x.Id);
            e.HasOne<TemplateVersion>().WithMany().HasForeignKey(x => x.TemplateVersionId);
        });
        b.Entity<StepRun>(e =>
        {
            e.ToTable("step_run"); e.HasKey(x => x.Id);
            e.Property(x => x.Units).HasColumnType("jsonb");
            e.HasOne<Instance>().WithMany().HasForeignKey(x => x.InstanceId);
        });
        b.Entity<WfTask>(e =>
        {
            e.ToTable("task"); e.HasKey(x => x.Id);
            e.Ignore(x => x.Code);
            e.HasOne<Instance>().WithMany().HasForeignKey(x => x.InstanceId);
            e.HasOne<StepRun>().WithMany().HasForeignKey(x => x.StepRunId);
        });
        b.Entity<WfComment>(e => { e.ToTable("comment"); e.HasKey(x => x.Id); e.HasOne<Instance>().WithMany().HasForeignKey(x => x.InstanceId); });
        b.Entity<Delegation>(e => { e.ToTable("delegation"); e.HasKey(x => x.Id); });
        b.Entity<AdminAction>(e => { e.ToTable("admin_action"); e.HasKey(x => x.Id); e.HasOne<Instance>().WithMany().HasForeignKey(x => x.InstanceId); });
        b.Entity<SlaMark>(e => { e.ToTable("sla_mark"); e.HasKey(x => new { x.TaskId, x.Milestone }); });
    }

    /// <summary>Next WT number (a shared sequence; numbers are unique per tenant by the index).</summary>
    public async Task<long> NextTaskNumberAsync(CancellationToken ct) =>
        (await Database.SqlQueryRaw<long>("SELECT nextval('wf.task_number') AS \"Value\"").ToListAsync(ct))[0];
}
