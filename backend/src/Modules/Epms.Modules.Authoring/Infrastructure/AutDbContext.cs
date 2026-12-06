using Epms.Kernel.Data;
using Epms.Modules.Authoring.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Authoring.Infrastructure;

public sealed class AutDbContext(DbContextOptions<AutDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "aut";

    public DbSet<Template> Templates => Set<Template>();
    public DbSet<TemplateSection> TemplateSections => Set<TemplateSection>();
    public DbSet<ContentVariant> Variants => Set<ContentVariant>();
    public DbSet<ClauseProjection> Clauses => Set<ClauseProjection>();
    public DbSet<CommentThread> Threads => Set<CommentThread>();
    public DbSet<Comment> Comments => Set<Comment>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<ExportJob> Exports => Set<ExportJob>();
    public DbSet<AutSettings> Settings => Set<AutSettings>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<Template>(e => { e.ToTable("template"); e.HasKey(x => x.Id); e.Property(x => x.ContentJson).HasColumnType("jsonb"); });
        b.Entity<TemplateSection>(e => { e.ToTable("template_section"); e.HasKey(x => new { x.TenantId, x.TemplateId, x.Key }); });
        b.Entity<TemplateSection>().HasOne<Template>().WithMany().HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ContentVariant>(e =>
        {
            e.ToTable("content_variant");
            e.HasKey(x => x.Id);
            e.Property(x => x.ContentJson).HasColumnType("jsonb");
            e.Property(x => x.Etag).IsConcurrencyToken();
        });
        b.Entity<ClauseProjection>(e => { e.ToTable("clause"); e.HasKey(x => new { x.TenantId, x.VariantId, x.StableKey }); });
        b.Entity<ClauseProjection>().HasOne<ContentVariant>().WithMany().HasForeignKey(x => x.VariantId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<CommentThread>(e => { e.ToTable("comment_thread"); e.HasKey(x => x.Id); e.Property(x => x.Anchor).HasColumnType("jsonb"); });
        b.Entity<CommentThread>().HasOne<ContentVariant>().WithMany().HasForeignKey(x => x.VariantId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<Comment>(e => { e.ToTable("comment"); e.HasKey(x => x.Id); });
        b.Entity<Comment>().HasOne<CommentThread>().WithMany().HasForeignKey(x => x.ThreadId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<Attachment>(e => { e.ToTable("attachment"); e.HasKey(x => x.Id); });
        b.Entity<ExportJob>(e => { e.ToTable("export_job"); e.HasKey(x => x.Id); });
        b.Entity<AutSettings>(e => { e.ToTable("settings"); e.HasKey(x => x.TenantId); e.Property(x => x.Version).IsConcurrencyToken(); });
    }
}
