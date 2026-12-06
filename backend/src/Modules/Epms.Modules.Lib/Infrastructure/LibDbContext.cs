using Epms.Kernel.Data;
using Epms.Modules.Lib.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Lib.Infrastructure;

public sealed class LibDbContext(DbContextOptions<LibDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "lib";

    public DbSet<Document> Documents => Set<Document>();
    public DbSet<DocumentRelation> Relations => Set<DocumentRelation>();
    public DbSet<RestrictedAssignment> Assignments => Set<RestrictedAssignment>();
    public DbSet<Favourite> Favourites => Set<Favourite>();
    public DbSet<RecentView> RecentViews => Set<RecentView>();
    public DbSet<SavedView> SavedViews => Set<SavedView>();
    public DbSet<DocumentViewStat> ViewStats => Set<DocumentViewStat>();
    public DbSet<SeedClause> SeedClauses => Set<SeedClause>();
    public DbSet<AttachmentText> AttachmentTexts => Set<AttachmentText>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<Document>(e =>
        {
            e.ToTable("document");
            e.HasKey(x => x.Id);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.Custom).HasColumnType("jsonb");
            e.HasOne<Document>().WithMany().HasForeignKey(x => x.ParentDocumentId).OnDelete(DeleteBehavior.ClientNoAction);
        });
        // Foreign keys without navigations, so EF inserts a new document before the rows that point to it.
        b.Entity<DocumentRelation>().HasOne<Document>().WithMany().HasForeignKey(x => x.FromId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<DocumentRelation>().HasOne<Document>().WithMany().HasForeignKey(x => x.ToId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<RestrictedAssignment>().HasOne<Document>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<Favourite>().HasOne<Document>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<RecentView>().HasOne<Document>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<DocumentViewStat>().HasOne<Document>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<SeedClause>().HasOne<Document>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<AttachmentText>().HasOne<Document>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<DocumentRelation>(e => { e.ToTable("document_relation"); e.HasKey(x => x.Id); });
        b.Entity<RestrictedAssignment>(e => { e.ToTable("restricted_assignment"); e.HasKey(x => new { x.TenantId, x.DocumentId, x.PrincipalType, x.PrincipalId }); });
        b.Entity<Favourite>(e => { e.ToTable("favourite"); e.HasKey(x => new { x.TenantId, x.UserId, x.DocumentId }); });
        b.Entity<RecentView>(e => { e.ToTable("recent_view"); e.HasKey(x => new { x.TenantId, x.UserId, x.DocumentId }); });
        b.Entity<SavedView>(e => { e.ToTable("saved_view"); e.HasKey(x => x.Id); e.Property(x => x.Query).HasColumnType("jsonb"); });
        b.Entity<DocumentViewStat>(e => { e.ToTable("document_view_stat"); e.HasKey(x => new { x.TenantId, x.DocumentId, x.Day }); });
        b.Entity<SeedClause>(e => { e.ToTable("seed_clause"); e.HasKey(x => new { x.TenantId, x.DocumentId, x.StableKey }); });
        b.Entity<AttachmentText>(e => { e.ToTable("attachment_text"); e.HasKey(x => new { x.TenantId, x.DocumentId, x.FileId }); });
    }
}
