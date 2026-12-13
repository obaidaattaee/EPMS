using Epms.Kernel.Data;
using Epms.Modules.Trn.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Trn.Infrastructure;

public sealed class TrnDbContext(DbContextOptions<TrnDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "trn";

    public DbSet<Quiz> Quizzes => Set<Quiz>();
    public DbSet<Question> Questions => Set<Question>();
    public DbSet<QuestionOption> Options => Set<QuestionOption>();
    public DbSet<Attempt> Attempts => Set<Attempt>();
    public DbSet<ExtraAttempt> ExtraAttempts => Set<ExtraAttempt>();
    public DbSet<LearningAid> LearningAids => Set<LearningAid>();
    public DbSet<LmsLink> LmsLinks => Set<LmsLink>();
    public DbSet<LmsCompletion> LmsCompletions => Set<LmsCompletion>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<Quiz>(e => { e.ToTable("quiz"); e.HasKey(x => x.Id); e.Property(x => x.Version).IsConcurrencyToken(); });
        b.Entity<Question>(e => { e.ToTable("question"); e.HasKey(x => x.Id); e.HasOne<Quiz>().WithMany().HasForeignKey(x => x.QuizId); e.Ignore(x => x.IsPendingAi); });
        b.Entity<QuestionOption>(e => { e.ToTable("question_option"); e.HasKey(x => x.Id); e.HasOne<Question>().WithMany().HasForeignKey(x => x.QuestionId).OnDelete(DeleteBehavior.Cascade); });
        b.Entity<Attempt>(e =>
        {
            e.ToTable("attempt"); e.HasKey(x => x.Id);
            e.Property(x => x.OptionOrder).HasColumnType("jsonb");
            e.Property(x => x.Answers).HasColumnType("jsonb");
            e.HasOne<Quiz>().WithMany().HasForeignKey(x => x.QuizId);
        });
        b.Entity<ExtraAttempt>(e => { e.ToTable("extra_attempt"); e.HasKey(x => x.Id); });
        b.Entity<LearningAid>(e => { e.ToTable("learning_aid"); e.HasKey(x => x.Id); e.Ignore(x => x.IsPendingAi); });
        b.Entity<LmsLink>(e => { e.ToTable("lms_link"); e.HasKey(x => x.Id); });
        b.Entity<LmsCompletion>(e => { e.ToTable("lms_completion"); e.HasKey(x => x.Id); e.HasOne<LmsLink>().WithMany().HasForeignKey(x => x.LmsLinkId); });
    }
}
