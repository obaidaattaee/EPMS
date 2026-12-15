using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Imports;
using Epms.Kernel.Modules;
using Epms.Kernel.Tenancy;
using Epms.Modules.Rpt.Application;
using Epms.Modules.Rpt.Contracts;
using Epms.Modules.Rpt.Endpoints;
using Epms.Modules.Rpt.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Rpt;

/// <summary>Reporting and dashboards (M17): read model fed by events, dashboard, analytics RP-02…RP-10, saved reports, exports and schedules.</summary>
public sealed class RptModule : IModule
{
    public string Key => "rpt";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        RegisterErrors();
        services.AddDbContext<RptDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));
        services.AddScoped<RptAccess>();
        services.AddScoped<ScopeResolver>();
        services.AddScoped<RptSql>();
        services.AddScoped<Names>();
        services.AddScoped<DocGuard>();
        services.AddScoped<WeightsReader>();
        services.AddScoped<Periods>();
        services.AddScoped<AiSwitch>();
        services.AddScoped<TenantName>();
        services.AddScoped<Projector>();
        services.AddScoped<FeedWriter>();
        services.AddScoped<RptProjectionHandler>();
        services.AddScoped<CatchUpJob>();
        services.AddScoped<DashboardQueries>();
        services.AddScoped<AttentionReminder>();
        services.AddScoped<AnalyticsQueries>();
        services.AddScoped<DatasetRegistry>();
        services.AddScoped<IReportDataset>(sp => sp.GetRequiredService<DatasetRegistry>());
        services.AddScoped<SavedReports>();
        services.AddScoped<ReportQuery>();
        services.AddScoped<IReportQuery>(sp => sp.GetRequiredService<ReportQuery>());
        services.AddScoped<ExportRenderer>();
        services.AddScoped<IExportRenderer>(sp => sp.GetRequiredService<ExportRenderer>());
        services.AddScoped<ExportBuilder>();
        services.AddScoped<ExportService>();
        services.AddScoped<ExportJobRunner>();
        services.AddScoped<RunAs>();
        services.AddScoped<Schedules>();
        services.AddScoped<ScheduleRunner>();
        services.AddScoped<ScheduleRunnerJob>();
        services.AddScoped<SnapshotService>();
        services.AddScoped<SnapshotJob>();
        services.AddScoped<WeightsService>();
        services.AddScoped<IImporter, HistoryImporter>();
    }

    private static void RegisterErrors()
    {
        void E(string code, string en, string ar) => ErrorCatalog.Register(code, en, ar);
        E("scope_not_allowed", "You can't view reports in that scope.", "لا يمكنك عرض التقارير ضمن هذا النطاق.");
        E("period_invalid", "Choose a valid period.", "اختر فترة صحيحة.");
        E("section_not_found", "That analytics section doesn't exist.", "قسم التحليلات هذا غير موجود.");
        E("drill_unavailable", "There are no underlying records to show here.", "لا توجد سجلات تفصيلية لعرضها هنا.");
        E("drill_key_invalid", "That drill-down target isn't valid.", "هدف التفصيل غير صالح.");
        E("weights_must_total_100", "The four weights must add up to 100%.", "يجب أن يكون مجموع الأوزان الأربعة 100%.");
        E("unknown_source", "That data source doesn't exist.", "مصدر البيانات هذا غير موجود.");
        E("unknown_group_by", "You can't group this source by that field.", "لا يمكن تجميع هذا المصدر حسب هذا الحقل.");
        E("unknown_field", "One of the fields isn't available for this source.", "أحد الحقول غير متاح لهذا المصدر.");
        E("fields_required", "Pick at least one field.", "اختر حقلًا واحدًا على الأقل.");
        E("report_not_found", "We couldn't find that report.", "تعذّر العثور على هذا التقرير.");
        E("report_name_taken", "A report with this name already exists.", "يوجد تقرير بهذا الاسم.");
        E("schedule_not_found", "We couldn't find that schedule.", "تعذّر العثور على هذه الجدولة.");
        E("group_not_found", "We couldn't find that group.", "تعذّر العثور على هذه المجموعة.");
        E("recipient_not_permitted", "A recipient isn't allowed to view this report.", "أحد المستلمين غير مسموح له بعرض هذا التقرير.");
        E("target_invalid", "That export target isn't valid.", "هدف التصدير غير صالح.");
        E("format_invalid", "Choose PDF, Excel or CSV.", "اختر PDF أو Excel أو CSV.");
        E("export_not_found", "We couldn't find that export.", "تعذّر العثور على هذا التصدير.");
        E("export_not_ready", "The export is still being prepared.", "لا يزال التصدير قيد الإعداد.");
        E("export_expired", "This export has expired. Run it again.", "انتهت صلاحية هذا التصدير. أعد تشغيله.");
    }

    public void RegisterEvents(EventRegistry registry)
    {
        foreach (var e in RptProjectionHandler.Events) registry.AddHandler(e, typeof(RptProjectionHandler));
    }

    public void MapEndpoints(IEndpointRouteBuilder app)
    {
        RptEndpoints.Map(app);
        var jobs = app.ServiceProvider.GetRequiredService<IJobScheduler>();
        jobs.RecurringPerTenant<SnapshotJob>("rpt.daily-snapshot", "30 0 * * *");
        jobs.RecurringPerTenant<ScheduleRunnerJob>("rpt.schedule-runner", "*/5 * * * *");
    }

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => RptSeeder.SeedAsync(services, tenant, ct);
}
