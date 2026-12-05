using Epms.Kernel.Data;
using Epms.Modules.Adm.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Adm.Infrastructure;

public sealed class AdmDbContext(DbContextOptions<AdmDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "adm";

    public DbSet<OrgUnit> OrgUnits => Set<OrgUnit>();
    public DbSet<Location> Locations => Set<Location>();
    public DbSet<JobTitle> JobTitles => Set<JobTitle>();
    public DbSet<Group> Groups => Set<Group>();
    public DbSet<GroupMember> GroupMembers => Set<GroupMember>();
    public DbSet<DocumentType> DocumentTypes => Set<DocumentType>();
    public DbSet<MetadataField> MetadataFields => Set<MetadataField>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Tag> Tags => Set<Tag>();
    public DbSet<Classification> Classifications => Set<Classification>();
    public DbSet<CalendarSettings> Calendars => Set<CalendarSettings>();
    public DbSet<Holiday> Holidays => Set<Holiday>();
    public DbSet<ReminderPolicyRow> ReminderPolicies => Set<ReminderPolicyRow>();
    public DbSet<BrandingSettings> Brandings => Set<BrandingSettings>();
    public DbSet<ConfigVersion> ConfigVersions => Set<ConfigVersion>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<OrgUnit>(e => { e.ToTable("org_unit"); e.HasKey(x => x.Id); e.Property(x => x.Version).IsConcurrencyToken(); });
        b.Entity<Location>(e => { e.ToTable("location"); e.HasKey(x => x.Id); e.Property(x => x.Version).IsConcurrencyToken(); });
        b.Entity<JobTitle>(e => { e.ToTable("job_title"); e.HasKey(x => x.Id); e.Property(x => x.Version).IsConcurrencyToken(); });
        b.Entity<Group>(e =>
        {
            e.ToTable("group");
            e.HasKey(x => x.Id);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.Rule).HasColumnType("jsonb");
        });
        b.Entity<GroupMember>(e => { e.ToTable("group_member"); e.HasKey(x => new { x.GroupId, x.UserId }); });
        b.Entity<DocumentType>(e => { e.ToTable("document_type"); e.HasKey(x => x.Id); e.Property(x => x.Version).IsConcurrencyToken(); });
        b.Entity<MetadataField>(e =>
        {
            e.ToTable("metadata_field");
            e.HasKey(x => x.Id);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.Options).HasColumnType("jsonb");
        });
        b.Entity<Category>(e => { e.ToTable("category"); e.HasKey(x => x.Id); e.Property(x => x.Version).IsConcurrencyToken(); });
        b.Entity<Tag>(e => { e.ToTable("tag"); e.HasKey(x => x.Id); });
        b.Entity<Classification>(e => { e.ToTable("classification"); e.HasKey(x => new { x.TenantId, x.Key }); e.Property(x => x.Version).IsConcurrencyToken(); });
        b.Entity<CalendarSettings>(e => { e.ToTable("calendar"); e.HasKey(x => x.TenantId); e.Property(x => x.Version).IsConcurrencyToken(); });
        b.Entity<Holiday>(e => { e.ToTable("holiday"); e.HasKey(x => x.Id); });
        b.Entity<ReminderPolicyRow>(e =>
        {
            e.ToTable("reminder_policy");
            e.HasKey(x => new { x.TenantId, x.Kind });
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.Steps).HasColumnType("jsonb");
        });
        b.Entity<BrandingSettings>(e => { e.ToTable("branding"); e.HasKey(x => x.TenantId); e.Property(x => x.Version).IsConcurrencyToken(); });
        b.Entity<ConfigVersion>(e => { e.ToTable("config_version"); e.HasKey(x => x.Id); e.Property(x => x.Snapshot).HasColumnType("jsonb"); });
    }
}
