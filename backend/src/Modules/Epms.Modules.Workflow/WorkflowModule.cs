using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Modules;
using Epms.Kernel.Tenancy;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Workflow.Application;
using Epms.Modules.Workflow.Contracts;
using Epms.Modules.Workflow.Endpoints;
using Epms.Modules.Workflow.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Workflow;

/// <summary>Workflow and approval (M08): versioned templates, the generic approval engine, SLAs and escalation, SoD, delegation and the reviewer screens' API.</summary>
public sealed class WorkflowModule : IModule
{
    public string Key => "wf";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        RegisterErrors();
        services.AddDbContext<WfDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));
        services.AddScoped<IApprovalSubject, DocumentVersionSubject>();
        services.AddScoped<Epms.Modules.Authoring.Contracts.IVersionReviewers, VersionReviewers>();
        services.AddScoped<AssigneeResolver>();
        services.AddScoped<WfNotifier>();
        services.AddScoped<ApprovalEngine>();
        services.AddScoped<IApprovalEngine>(sp => sp.GetRequiredService<ApprovalEngine>());
        services.AddScoped<IApprovalSeeding>(sp => sp.GetRequiredService<ApprovalEngine>());
        services.AddScoped<IApprovalReader, ApprovalReader>();
        services.AddScoped<ITenantCalendarAccessor, TenantCalendarAccessor>();
        services.AddScoped<TemplateService>();
        services.AddScoped<SubmissionService>();
        services.AddScoped<InboxService>();
        services.AddScoped<Epms.Kernel.Tasks.ITaskSource, ApproveTaskSource>();
        services.AddScoped<IDelegationReader, DelegationReader>();
        services.AddScoped<DelegationService>();
        services.AddScoped<Epms.Kernel.Imports.IImporter, DelegationImporter>();
        services.AddScoped<Epms.Kernel.Imports.IImporter, WorkflowTemplateImporter>();
        services.AddScoped<SlaSweepJob>();
        services.AddScoped<LeaverHandler>();
        services.AddScoped<ContentChangedHandler>();
    }

    private static void RegisterErrors()
    {
        void E(string code, string en, string ar) => ErrorCatalog.Register(code, en, ar);
        E("workflow_not_found", "We couldn't find that workflow.", "تعذّر العثور على مسار الاعتماد هذا.");
        E("graph_invalid", "The workflow has errors. Fix the highlighted steps.", "يحتوي المسار على أخطاء. صحّح الخطوات المميّزة.");
        E("name_required", "Enter the name in English and Arabic.", "أدخل الاسم بالإنجليزية والعربية.");
        E("restart_from_invalid", "Choose where a returned document restarts.", "اختر من أين يبدأ المستند المُعاد.");
        E("graph_too_large", "A workflow can have at most 60 steps.", "يمكن أن يضم المسار 60 خطوة كحد أقصى.");
        E("unknown_subject_kind", "This kind of item can't be approved here.", "لا يمكن اعتماد هذا النوع من العناصر هنا.");
        E("sample_not_found", "We couldn't find that sample document.", "تعذّر العثور على المستند النموذجي.");
        E("subject_not_found", "We couldn't find the item being approved.", "تعذّر العثور على العنصر المطلوب اعتماده.");
        E("instance_exists", "This version is already in an approval workflow.", "هذا الإصدار في مسار اعتماد بالفعل.");
        E("no_workflow_configured", "No approval workflow applies to this document. Ask a policy admin to set one up.", "لا ينطبق أي مسار اعتماد على هذا المستند. اطلب من مسؤول السياسات إعداده.");
        E("no_eligible_assignee", "Nobody can take this step. Ask a policy admin to check the workflow.", "لا يوجد من يتولى هذه الخطوة. اطلب من مسؤول السياسات مراجعة المسار.");
        E("submission_blocked", "Complete the missing items before you submit.", "أكمل العناصر الناقصة قبل الإرسال.");
        E("justification_too_short", "Explain the urgency in at least 20 characters.", "اشرح سبب الاستعجال في 20 حرفًا على الأقل.");
        E("already_submitted", "This version is already in review.", "هذا الإصدار قيد المراجعة بالفعل.");
        E("task_not_found", "We couldn't find that task.", "تعذّر العثور على هذه المهمة.");
        E("instance_not_found", "We couldn't find that approval.", "تعذّر العثور على هذا الاعتماد.");
        E("invalid_decision", "Choose a decision.", "اختر قرارًا.");
        E("comment_required", "A comment is required to reject or return.", "التعليق مطلوب عند الرفض أو الإعادة.");
        E("comment_too_long", "The comment is too long.", "التعليق طويل جدًا.");
        E("not_assignee", "This task isn't assigned to you.", "هذه المهمة غير مسندة إليك.");
        E("sod_violation", "Segregation of duties: you can't approve something you wrote or requested, and a requester's manager can't approve it alone.", "فصل المهام: لا يمكنك اعتماد ما كتبته أو طلبته، ولا يعتمد مدير مقدّم الطلب وحده.");
        E("subject_changed", "The version changed after it was submitted. The decision wasn't recorded.", "تغيّر الإصدار بعد إرساله، ولم يُسجَّل القرار.");
        E("already_decided", "A decision is already recorded on this task.", "سُجّل قرار على هذه المهمة بالفعل.");
        E("task_closed", "This task is no longer open.", "لم تعد هذه المهمة مفتوحة.");
        E("instance_paused", "The workflow is waiting for the author's reply.", "المسار بانتظار رد الكاتب.");
        E("instance_closed", "This approval has ended.", "انتهى هذا الاعتماد.");
        E("not_waiting_for_info", "Nobody asked for more information.", "لم يُطلب أي معلومات إضافية.");
        E("not_author", "Only the author can reply.", "يمكن للكاتب فقط الرد.");
        E("body_required", "Write a message.", "اكتب رسالة.");
        E("reason_missing", "Enter a reason.", "أدخل السبب.");
        E("reassign_ineligible", "That person can't take this task.", "لا يمكن لهذا الشخص تولي هذه المهمة.");
        E("delegate_ineligible", "That person can't take this task: they must be an approver and not an editor of this version.", "لا يمكن لهذا الشخص تولي المهمة: يجب أن يكون معتمدًا وألا يكون محررًا لهذا الإصدار.");
        E("delegation_overlap", "You already have a delegation in that period.", "لديك تفويض في هذه الفترة بالفعل.");
        E("delegation_not_found", "We couldn't find that delegation.", "تعذّر العثور على هذا التفويض.");
        E("invalid_range", "The end date must be on or after the start date.", "يجب أن يكون تاريخ الانتهاء في يوم البدء أو بعده.");
        E("range_in_past", "The period has already ended.", "انتهت هذه الفترة بالفعل.");
    }

    public void RegisterEvents(EventRegistry registry)
    {
        registry.AddHandler(typeof(UserDeactivated), typeof(LeaverHandler));
        registry.AddHandler(typeof(ContentSaved), typeof(ContentChangedHandler));
    }

    public void MapEndpoints(IEndpointRouteBuilder app)
    {
        WfEndpoints.Map(app);
        app.ServiceProvider.GetRequiredService<IJobScheduler>().RecurringPerTenant<SlaSweepJob>("wf.sla", "5 * * * *");
    }

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => WfSeeder.SeedAsync(services, tenant, ct);
}
