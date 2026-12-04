using Epms.Kernel.Data;
using Epms.Modules.Sample.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Sample.Infrastructure;

public sealed class SampleDbContext(DbContextOptions<SampleDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "sample";

    public DbSet<Item> Items => Set<Item>();
    public DbSet<ItemStats> Stats => Set<ItemStats>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<Item>(e =>
        {
            e.ToTable("item");
            e.HasKey(x => x.Id);
            e.Property(x => x.Code).HasMaxLength(Item.CodeMax);
            e.Property(x => x.Name).HasMaxLength(Item.NameMax);
            e.Property(x => x.Version).IsConcurrencyToken();
        });
        b.Entity<ItemStats>(e =>
        {
            e.ToTable("item_stats");
            e.HasKey(x => x.TenantId);
        });
    }
}
