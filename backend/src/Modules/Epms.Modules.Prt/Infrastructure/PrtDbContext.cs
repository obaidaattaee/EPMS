using Epms.Kernel.Data;
using Epms.Modules.Prt.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Prt.Infrastructure;

public sealed class PrtDbContext(DbContextOptions<PrtDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "prt";

    public DbSet<OwnerQuestion> Questions => Set<OwnerQuestion>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<OwnerQuestion>(e => { e.ToTable("owner_question"); e.HasKey(x => x.Id); });
    }
}
