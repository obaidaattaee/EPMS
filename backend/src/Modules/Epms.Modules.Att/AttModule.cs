using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Imports;
using Epms.Kernel.Modules;
using Epms.Kernel.Tenancy;
using Epms.Modules.Att.Application;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Att.Endpoints;
using Epms.Modules.Att.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Pub.Contracts;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Att;

/// <summary>Attestation and campaigns (M10): requests on publish, read-proof and quiz gates, immutable records, reminders and escalation, campaigns, team view, evidence.</summary>
public sealed class AttModule : IModule
{
    public string Key => "att";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        RegisterErrors();
        services.AddDbContext<AttDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));
        services.AddHttpClient<EvidencePdf>(c => c.Timeout = TimeSpan.FromSeconds(90))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(5) });
        services.AddScoped<IPdfRenderer>(sp => sp.GetRequiredService<EvidencePdf>());
        services.AddHttpClient("att-webhook", c => c.Timeout = TimeSpan.FromSeconds(15));
        services.AddScoped<AttNotifier>();
        services.AddScoped<Statements>();
        services.AddScoped<AttScope>();
        services.AddScoped<IQuizGate, NoQuizGate>();
        services.AddScoped<ITrainingGate, NoTrainingGate>(); // M11 registers the real one after this module
        services.AddScoped<AssignmentService>();
        services.AddScoped<AttestationService>();
        services.AddScoped<Contracts.IChannelAttestation, ChannelAttestationService>();
        services.AddScoped<DisciplinaryService>();
        services.AddScoped<DisciplinaryWebhookJob>();
        services.AddScoped<TeamService>();
        services.AddScoped<CampaignService>();
        services.AddScoped<EvidenceService>();
        services.AddScoped<IAttestationEvidence>(sp => sp.GetRequiredService<EvidenceService>());
        services.AddScoped<OfflineService>();
        services.AddScoped<IImporter, OfflineImporter>();
        services.AddScoped<IAttestationReader, AttestationReader>();
        services.AddScoped<Epms.Kernel.Tasks.ITaskSource, AttestTaskSource>();
        services.AddScoped<IAssignedDocuments, AssignedDocuments>();
        services.AddScoped<AttSweepJob>();
        services.AddScoped<PublishedHandler>();
        services.AddScoped<MembershipHandler>();
        services.AddScoped<RetiredHandler>();
        services.AddScoped<UserLeftHandler>();
        services.AddScoped<RollingCampaignJoinerHandler>();
    }

    private static void RegisterErrors()
    {
        void E(string code, string en, string ar) => ErrorCatalog.Register(code, en, ar);
        E("attestation_not_found", "We couldn't find that acknowledgment.", "تعذّر العثور على هذا الإقرار.");
        E("campaign_nothing_to_assign", "Everyone in this audience has already acknowledged these documents or is completing them in another campaign.", "جميع الأشخاص في هذا الجمهور أقرّوا بهذه المستندات أو يُكملونها ضمن حملة أخرى.");
        E("attestation_closed", "This acknowledgment is already closed.", "هذا الإقرار مغلق بالفعل.");
        E("read_proof_not_met", "Complete the reading steps before acknowledging.", "أكمل خطوات القراءة قبل الإقرار.");
        E("quiz_not_passed", "Pass the quiz before acknowledging.", "اجتز الاختبار قبل الإقرار.");
        E("training_not_completed", "Complete the required training before acknowledging.", "أكمل التدريب المطلوب قبل الإقرار.");
        E("document_retired", "This document has been retired and can't be acknowledged.", "أُوقف العمل بهذه الوثيقة ولا يمكن الإقرار بها.");
        E("version_superseded", "A newer version is in force. Reload to read it.", "يوجد إصدار أحدث ساري المفعول. أعد التحميل لقراءته.");
        E("statement_changed", "The statement changed. Reload and read it again.", "تغيّر نص الإقرار. أعد التحميل واقرأه مجددًا.");
        E("agreement_required", "Tick the box to agree with the statement.", "ضع علامة للموافقة على نص الإقرار.");
        E("language_invalid", "Choose English or Arabic.", "اختر الإنجليزية أو العربية.");
        E("reason_required", "Give a reason of at least 10 characters.", "اكتب سببًا لا يقل عن 10 أحرف.");
        E("note_too_long", "The note can have at most 500 characters.", "يمكن أن تحتوي الملاحظة على 500 حرف كحد أقصى.");
        E("people_required", "Choose at least one person.", "اختر شخصًا واحدًا على الأقل.");
        E("user_not_found", "We couldn't find that person.", "تعذّر العثور على هذا الشخص.");
        E("campaign_not_found", "We couldn't find that campaign.", "تعذّر العثور على هذه الحملة.");
        E("name_required", "Enter a name of at least 3 characters.", "أدخل اسمًا لا يقل عن 3 أحرف.");
        E("documents_required", "Choose between 1 and 20 documents.", "اختر من وثيقة إلى 20 وثيقة.");
        E("document_not_eligible", "Only published documents that require acknowledgment can be added.", "يمكن إضافة الوثائق المنشورة التي تتطلب إقرارًا فقط.");
        E("due_date_invalid", "Choose a due date from today on.", "اختر تاريخ استحقاق من اليوم فصاعدًا.");
        E("rolling_days_invalid", "Enter between 1 and 365 days.", "أدخل من يوم إلى 365 يومًا.");
        E("evidence_required", "Upload the signed form.", "ارفع النموذج الموقّع.");
        E("evidence_not_clean", "Wait until the file has been scanned and is clean.", "انتظر حتى يُفحص الملف ويثبت خلوه من البرمجيات الضارة.");
        E("signed_on_future", "The signing date can't be in the future.", "لا يمكن أن يكون تاريخ التوقيع في المستقبل.");
        E("version_invalid", "Choose a version of this document.", "اختر إصدارًا من هذه الوثيقة.");
        E("already_acknowledged", "This person has already acknowledged this version.", "أقرّ هذا الشخص بهذا الإصدار بالفعل.");
        E("scope_invalid", "Choose what to export.", "اختر نطاق التصدير.");
        E("scope_id_invalid", "The export target isn't valid.", "هدف التصدير غير صالح.");
        E("format_invalid", "Choose PDF or CSV.", "اختر PDF أو CSV.");
        E("too_many_rows_for_pdf", "Too many records for a PDF. Export CSV instead.", "عدد السجلات كبير جدًا لملف PDF. صدّر CSV بدلًا منه.");
        E("pdf_unavailable", "The PDF service is unavailable. Try again shortly.", "خدمة PDF غير متاحة. حاول بعد قليل.");
        E("channel_invalid", "Choose how HR is told.", "اختر طريقة إبلاغ الموارد البشرية.");
        E("threshold_invalid", "Enter between 1 and 365 days.", "أدخل من يوم إلى 365 يومًا.");
        E("webhook_url_invalid", "Enter an https:// webhook address.", "أدخل عنوان webhook يبدأ بـ https://.");
        E("import_reference_not_found", "The person, document or version wasn't found.", "لم يُعثر على الشخص أو الوثيقة أو الإصدار.");
    }

    public void RegisterEvents(EventRegistry registry)
    {
        registry.AddHandler(typeof(VersionPublished), typeof(PublishedHandler));
        registry.AddHandler(typeof(AudienceMembershipChanged), typeof(MembershipHandler));
        registry.AddHandler(typeof(DocumentRetired), typeof(RetiredHandler));
        registry.AddHandler(typeof(UserDeactivated), typeof(UserLeftHandler));
        registry.AddHandler(typeof(UserProvisioned), typeof(RollingCampaignJoinerHandler));
    }

    public void MapEndpoints(IEndpointRouteBuilder app)
    {
        AttEndpoints.Map(app);
        app.ServiceProvider.GetRequiredService<IJobScheduler>().RecurringPerTenant<AttSweepJob>("att.sweep", "15 * * * *");
    }

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => AttSeeder.SeedAsync(services, tenant, ct);
}
