using Epms.Kernel.Imports;
using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Modules;
using Epms.Kernel.Tenancy;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Trn.Application;
using Epms.Modules.Trn.Contracts;
using Epms.Modules.Trn.Endpoints;
using Epms.Modules.Trn.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Trn;

/// <summary>Training and quizzes (M11): knowledge checks per version, the runner, learning aids, LMS links and completions.</summary>
/// <remarks>Registered after Att and Pub: its <see cref="IQuizGate"/> and <see cref="IKnowledgeCheck"/> replace their fallbacks.</remarks>
public sealed class TrnModule : IModule
{
    public string Key => "trn";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        RegisterErrors();
        services.AddDbContext<TrnDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));
        services.AddScoped<TrnAccess>();
        services.AddScoped<TrnNotifier>();
        services.AddScoped<QuizBuilderService>();
        services.AddScoped<AttemptService>();
        services.AddScoped<QuizStatsService>();
        services.AddScoped<LearningService>();
        services.AddScoped<LmsService>();
        services.AddScoped<IImporter, QuestionImporter>();
        services.AddScoped<IImporter, LmsCompletionImporter>();
        services.AddScoped<IImporter, LearningAidImporter>();
        services.AddScoped<IQuizGate, QuizGate>();
        services.AddScoped<IKnowledgeCheck, KnowledgeCheck>();
        services.AddScoped<Epms.Modules.Att.Contracts.ITrainingGate, TrainingGate>();
        services.AddScoped<IQuizDraftSink, QuizDraftSink>();
        services.AddScoped<ILearningDraftSink, LearningDraftSink>();
        services.AddScoped<IFaqWriter, FaqWriter>();
        services.AddScoped<FreezeOnPublishHandler>();
    }

    private static void RegisterErrors()
    {
        void E(string code, string en, string ar) => ErrorCatalog.Register(code, en, ar);
        E("quiz_not_found", "This document has no quiz.", "لا يوجد اختبار لهذه الوثيقة.");
        E("quiz_locked", "This quiz is locked because the version is published. Start a new version to change it.", "هذا الاختبار مقفل لأن الإصدار منشور. ابدأ إصدارًا جديدًا لتغييره.");
        E("quiz_invalid", "Fix the highlighted questions and settings.", "صحّح الأسئلة والإعدادات المشار إليها.");
        E("quiz_not_ready", "The quiz isn't ready yet.", "الاختبار غير جاهز بعد.");
        E("question_not_found", "We couldn't find that question.", "تعذّر العثور على هذا السؤال.");
        E("question_not_draft", "Only AI drafts can be accepted or discarded.", "يمكن قبول مسودات الذكاء الاصطناعي أو تجاهلها فقط.");
        E("no_open_attestation", "You have no open acknowledgment for this version.", "ليس لديك إقرار مفتوح لهذا الإصدار.");
        E("quiz_already_passed", "You have already passed this quiz.", "اجتزت هذا الاختبار بالفعل.");
        E("no_attempts_left", "No attempts left. The document owner has been notified.", "لم تتبقَّ محاولات. أُبلغ مالك الوثيقة.");
        E("attempt_not_found", "We couldn't find that attempt.", "تعذّر العثور على هذه المحاولة.");
        E("attempt_submitted", "This attempt has already been submitted.", "أُرسلت هذه المحاولة بالفعل.");
        E("answers_incomplete", "Answer every question before submitting.", "أجب عن كل الأسئلة قبل الإرسال.");
        E("attempts_remaining", "This person still has attempts left.", "لا تزال لدى هذا الشخص محاولات متبقية.");
        E("reason_too_long", "The reason can have at most 500 characters.", "يمكن أن يحتوي السبب على 500 حرف كحد أقصى.");
        E("learning_invalid", "Fix the highlighted fields.", "صحّح الحقول المشار إليها.");
        E("learning_aid_not_found", "We couldn't find that item.", "تعذّر العثور على هذا العنصر.");
        E("learning_aid_not_draft", "Only AI drafts can be accepted or discarded.", "يمكن قبول مسودات الذكاء الاصطناعي أو تجاهلها فقط.");
        E("lms_link_invalid", "Check the course title and https:// address.", "تحقق من عنوان الدورة ورابط https://.");
        E("lms_link_not_found", "We couldn't find that training link.", "تعذّر العثور على رابط التدريب.");
        E("lms_link_has_completions", "Completions are recorded for this link, so it can't be removed.", "سُجّلت إتمامات لهذا الرابط، لذا لا يمكن حذفه.");
        E("lms_completion_invalid", "The completion is missing a reference, date or valid score.", "ينقص الإتمام مرجعٌ أو تاريخ أو درجة صحيحة.");
        E("kind_invalid", "Unknown learning aid kind.", "نوع وسيلة التعلّم غير معروف.");
    }

    public void RegisterEvents(EventRegistry registry) => registry.AddHandler(typeof(VersionPublished), typeof(FreezeOnPublishHandler));

    public void MapEndpoints(IEndpointRouteBuilder app) => TrnEndpoints.Map(app);

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => TrnSeeder.SeedAsync(services, tenant, ct);
}
