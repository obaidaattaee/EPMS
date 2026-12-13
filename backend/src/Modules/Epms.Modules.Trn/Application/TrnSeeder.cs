using Epms.Kernel.Data;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Trn.Domain;
using Epms.Modules.Trn.Infrastructure;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Trn.Application;

/// <summary>
/// Seed (M11 §11), Nour tenant only and idempotent:
/// - POL-IT-0012 v3.1 (published): 3 questions from the document mockup, pass 80%, 2 attempts; frozen; learning aids (summary, 4 highlights
///   accepted from an AI draft, 2 FAQs) in EN and AR;
/// - POL-IT-0012 v4.0 (next version): 2 questions from the quiz mockup (§3.2, §3.3) and 2 AI drafts waiting for review (§3.5, §3.6);
/// - POL-IS-0001: LMS link "Security awareness 101" with Sara's completion.
/// </summary>
internal static class TrnSeeder
{
    private sealed record Q(string Type, string Clause, string En, string Ar, (string En, string Ar, bool Correct)[] Options, bool Ai = false);

    public static async Task SeedAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        if (tenant.Slug != "nour") return;
        var db = sp.GetRequiredService<TrnDbContext>();
        if (await db.Quizzes.AnyAsync(ct)) return;
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var docs = sp.GetRequiredService<IDocumentCatalogue>();
        var versions = sp.GetRequiredService<IVersionQueries>();
        var users = sp.GetRequiredService<IUserDirectory>();
        var now = sp.GetRequiredService<IClock>().UtcNow;
        var it = await docs.GetByCodeAsync("POL-IT-0012", ct);
        if (it is null) return;
        var published = await versions.GetPublishedAsync(it.Id, ct);
        var next = (await versions.ListAsync(it.Id, ct)).Where(v => v.Status is "draft" or "in_review" or "approved").MaxBy(v => v.CreatedAt);
        var noura = (await users.FindAsync("noura.alharbi@nour.example", 1, ct)).FirstOrDefault()?.Id;
        var sara = (await users.FindAsync("sara.alqahtani@nour.example", 1, ct)).FirstOrDefault()?.Id;

        Quiz AddQuiz(Guid versionId, IReadOnlyList<Q> questions, DateTimeOffset at)
        {
            var z = new Quiz
            {
                Id = Guid.CreateVersion7(), VersionId = versionId, DocumentId = it.Id, PassMark = 80, AttemptsAllowed = 2, Randomize = true,
                Status = questions.Any(q => q.Ai) ? QuizStatuses.Draft : QuizStatuses.Ready, UpdatedBy = noura, UpdatedAt = at,
            };
            db.Quizzes.Add(z);
            for (var i = 0; i < questions.Count; i++)
            {
                var s = questions[i];
                var q = new Question
                {
                    Id = Guid.CreateVersion7(), QuizId = z.Id, Order = i, Type = s.Type, TextEn = s.En, TextAr = s.Ar, ClauseKey = s.Clause, InBank = true,
                    Source = s.Ai ? AidSources.Ai : AidSources.Human, AiModel = s.Ai ? "claude-sonnet-5-5" : null,
                };
                db.Questions.Add(q);
                db.Options.AddRange(s.Options.Select((o, j) => new QuestionOption
                {
                    Id = Guid.CreateVersion7(), QuestionId = q.Id, Order = j, TextEn = o.En, TextAr = o.Ar, IsCorrect = o.Correct,
                }));
            }
            return z;
        }

        var password = new Q(QuestionTypes.Single, "c3-2", "Can you share your password with your manager?", "هل يمكنك مشاركة كلمة المرور مع مديرك؟",
            [("Yes, if they ask", "نعم إذا طلب", false), ("No, never", "لا، أبداً", true), ("Only by email", "فقط عبر البريد", false)]);
        await uow.ExecuteAsync(async c =>
        {
            Quiz? inForce = null;
            if (published is not null)
            {
                inForce = AddQuiz(published.Id,
                [
                    password,
                    new(QuestionTypes.Single, "c3-3", "Where may you store Confidential files?", "أين يمكنك تخزين الملفات السرية؟",
                        [("Personal cloud drive", "التخزين السحابي الشخصي", false), ("Company-approved storage", "التخزين المعتمد من الشركة", true), ("USB stick", "ذاكرة USB", false)]),
                    new(QuestionTypes.Single, "c3-6", "How soon must a lost laptop be reported?", "متى يجب الإبلاغ عن فقدان الحاسوب؟",
                        [("Within 2 hours", "خلال ساعتين", true), ("Within a week", "خلال أسبوع", false), ("No need", "لا حاجة", false)]),
                ], now.AddDays(-40));

                var accepted = now.AddDays(-38);
                db.LearningAids.AddRange(
                    new LearningAid
                    {
                        Id = Guid.CreateVersion7(), VersionId = published.Id, Kind = AidKinds.Summary, Source = AidSources.Human,
                        TextEn = "This policy explains how you may use Nour Holding's computers, accounts, networks and data. Use them mainly for work, protect your "
                            + "password and use multi-factor authentication, keep confidential data in company-approved storage, use only approved software, and "
                            + "report a lost or stolen device to the IT Service Desk within 2 hours.",
                        TextAr = "توضح هذه السياسة كيفية استخدام أجهزة شركة نور القابضة وحساباتها وشبكاتها وبياناتها. استخدمها للعمل أساساً، واحمِ كلمة المرور "
                            + "واستخدم المصادقة متعددة العوامل، واحفظ البيانات السرية في التخزين المعتمد من الشركة، واستخدم البرامج المعتمدة فقط، وأبلغ مكتب خدمة "
                            + "التقنية عن الجهاز المفقود أو المسروق خلال ساعتين.",
                    },
                    new LearningAid
                    {
                        Id = Guid.CreateVersion7(), VersionId = published.Id, Kind = AidKinds.Highlights, Source = AidSources.Ai, AiModel = "claude-sonnet-5-5",
                        AcceptedBy = noura, AcceptedAt = accepted,
                        TextEn = LearningRules.ToBullets([
                            "Company systems are for business use; limited personal use is fine.",
                            "Never share passwords. Use MFA everywhere it is offered.",
                            "Keep confidential data off personal devices, email and cloud.",
                            "Report a lost device to the IT Service Desk within 2 hours.",
                        ]),
                        TextAr = LearningRules.ToBullets([
                            "أنظمة الشركة للعمل، والاستخدام الشخصي المحدود مسموح.",
                            "لا تشارك كلمات المرور أبداً، واستخدم المصادقة متعددة العوامل.",
                            "أبقِ البيانات السرية بعيداً عن الأجهزة والبريد والتخزين الشخصي.",
                            "أبلغ عن الجهاز المفقود خلال ساعتين.",
                        ]),
                    },
                    new LearningAid
                    {
                        Id = Guid.CreateVersion7(), VersionId = published.Id, Kind = AidKinds.Faq, Order = 0, Source = AidSources.Human,
                        QEn = "Can I check personal email on my work laptop?", QAr = "هل يمكنني تصفح بريدي الشخصي على حاسوب العمل؟",
                        TextEn = "Yes, briefly, as long as you do not download or forward company data to it.",
                        TextAr = "نعم لفترة قصيرة، بشرط ألا تنزّل بيانات الشركة أو تحوّلها إليه.",
                    },
                    new LearningAid
                    {
                        Id = Guid.CreateVersion7(), VersionId = published.Id, Kind = AidKinds.Faq, Order = 1, Source = AidSources.PromotedQuestion, SourceRef = "seed",
                        QEn = "Who approves extra software?", QAr = "من يعتمد البرامج الإضافية؟",
                        TextEn = "Raise a request with the IT Service Desk; if it is not on the approved list, request an exception in EPMS.",
                        TextAr = "قدّم طلباً لمكتب خدمة التقنية؛ وإن لم يكن ضمن القائمة المعتمدة فاطلب استثناء عبر النظام.",
                    });
            }

            if (next is not null)
                AddQuiz(next.Id,
                [
                    password,
                    new(QuestionTypes.Single, "c3-3", "Where may you store Confidential files?", "أين يمكنك تخزين الملفات السرية؟",
                        [("Personal cloud", "السحابة الشخصية", false), ("Company-approved storage", "التخزين المعتمد", true), ("USB stick", "ذاكرة USB", false)]),
                    new(QuestionTypes.Single, "c3-5", "Which AI tools may you use for company work?", "ما أدوات الذكاء الاصطناعي المسموح بها في العمل؟",
                        [("Any public tool", "أي أداة عامة", false), ("Only approved tools", "الأدوات المعتمدة فقط", true), ("None at all", "لا شيء", false)], Ai: true),
                    new(QuestionTypes.Single, "c3-6", "How soon must you report a lost device?", "متى يجب الإبلاغ عن فقدان جهاز؟",
                        [("Within 2 hours", "خلال ساعتين", true), ("Within 1 day", "خلال يوم", false), ("Within 1 week", "خلال أسبوع", false)], Ai: true),
                ], now.AddDays(-2));

            if (await docs.GetByCodeAsync("POL-IS-0001", c) is { } security)
            {
                var link = new LmsLink
                {
                    Id = Guid.CreateVersion7(), DocumentId = security.Id, TitleEn = "Security awareness 101", TitleAr = "أساسيات الوعي الأمني",
                    Url = "https://learn.nour.example/courses/security-awareness-101", Kind = LmsKinds.Url, CreatedAt = now.AddDays(-60),
                };
                db.LmsLinks.Add(link);
                if (sara is { } s)
                    db.LmsCompletions.Add(new LmsCompletion
                    {
                        Id = Guid.CreateVersion7(), LmsLinkId = link.Id, UserId = s, CompletedAt = now.AddDays(-31), Score = 92, Source = "api", ExternalRef = "lms-seed-sara-101",
                    });
            }
            await db.SaveChangesAsync(c);
            // Published: frozen once its questions exist (the trigger refuses question changes on a frozen quiz).
            if (inForce is not null)
            {
                inForce.Frozen = true;
                await db.SaveChangesAsync(c);
            }
        }, ct);
    }
}
