using Epms.Kernel.Data;
using Epms.Modules.Vio.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Vio.Infrastructure;

/// <summary>Schema <c>vio</c>. Every query runs inside a <see cref="Application.VioScope"/> so the case-team RLS policy has its settings.</summary>
public sealed class VioDbContext(DbContextOptions<VioDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "vio";

    public DbSet<Category> Categories => Set<Category>();
    public DbSet<VioSettings> Settings => Set<VioSettings>();
    public DbSet<Case> Cases => Set<Case>();
    public DbSet<CaseKey> Keys => Set<CaseKey>();
    public DbSet<CaseMember> Members => Set<CaseMember>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<Note> Notes => Set<Note>();
    public DbSet<Evidence> Evidence => Set<Evidence>();
    public DbSet<StatusHistory> History => Set<StatusHistory>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<Category>(e => { e.ToTable("category"); e.HasKey(x => x.Id); });
        b.Entity<VioSettings>(e => { e.ToTable("settings"); e.HasKey(x => x.TenantId); });
        b.Entity<Case>(e =>
        {
            e.ToTable("case"); e.HasKey(x => x.Id);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Ignore(x => x.DisplayKey);
        });
        b.Entity<CaseKey>(e => { e.ToTable("case_key"); e.HasKey(x => x.CaseId); });
        b.Entity<CaseMember>(e => { e.ToTable("case_member"); e.HasKey(x => new { x.CaseId, x.UserId }); });
        b.Entity<Message>(e => { e.ToTable("message"); e.HasKey(x => x.Id); });
        b.Entity<Note>(e => { e.ToTable("note"); e.HasKey(x => x.Id); });
        b.Entity<Evidence>(e => { e.ToTable("evidence"); e.HasKey(x => x.Id); });
        b.Entity<StatusHistory>(e => { e.ToTable("status_history"); e.HasKey(x => x.Id); });
    }
}
