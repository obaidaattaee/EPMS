using Epms.Kernel.Data;
using Epms.Modules.Pub.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Pub.Infrastructure;

public sealed class PubDbContext(DbContextOptions<PubDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "pub";

    public DbSet<AudienceRuleRow> AudienceRules => Set<AudienceRuleRow>();
    public DbSet<Publication> Publications => Set<Publication>();
    public DbSet<PublicationLanguage> PublicationLanguages => Set<PublicationLanguage>();
    public DbSet<AudienceMember> Members => Set<AudienceMember>();
    public DbSet<Retirement> Retirements => Set<Retirement>();
    public DbSet<PublicLink> PublicLinks => Set<PublicLink>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<AudienceRuleRow>(e => { e.ToTable("audience_rule"); e.HasKey(x => x.Id); e.Property(x => x.Rules).HasColumnType("jsonb"); });
        b.Entity<Publication>(e =>
        {
            e.ToTable("publication"); e.HasKey(x => x.Id);
            e.Property(x => x.ReadProof).HasColumnType("jsonb");
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasOne<AudienceRuleRow>().WithMany().HasForeignKey(x => x.AudienceRuleId);
        });
        // Foreign keys are declared so EF inserts parents before children within one SaveChanges.
        b.Entity<PublicationLanguage>(e =>
        {
            e.ToTable("publication_language"); e.HasKey(x => new { x.PublicationId, x.Language });
            e.HasOne<Publication>().WithMany().HasForeignKey(x => x.PublicationId);
        });
        b.Entity<AudienceMember>(e =>
        {
            e.ToTable("audience_member");
            e.HasOne<Publication>().WithMany().HasForeignKey(x => x.PublicationId);
            // History rows share (publication, user); the open one is unique. EF needs a key: the added time completes it.
            e.HasKey(x => new { x.PublicationId, x.UserId, x.AddedAt });
        });
        b.Entity<Retirement>(e => { e.ToTable("retirement"); e.HasKey(x => x.Id); e.Ignore(x => x.State); e.HasOne<Publication>().WithMany().HasForeignKey(x => x.PublicationId); });
        b.Entity<PublicLink>(e => { e.ToTable("public_link"); e.HasKey(x => x.Id); });
    }
}
