using System.Text.Json;
using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Int.Contracts;
using Epms.Modules.Int.Domain;
using Epms.Modules.Int.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Int.Application;

/// <summary>HR sync (ADM-02, INT-02): source, runs, joiner/mover/leaver engine, override, schedule and the §11 seed.</summary>
internal sealed class HrArea : IIntArea
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        void E(string code, string en, string ar) => ErrorCatalog.Register(code, en, ar);
        E("hr_source_not_configured", "Set up the HR source first.", "اضبط مصدر الموارد البشرية أولاً.");
        E("sync_running", "A sync is already running or waiting for confirmation.", "توجد مزامنة قيد التشغيل أو بانتظار التأكيد.");
        E("hr_run_not_found", "We couldn't find that sync run.", "تعذّر العثور على تشغيل المزامنة هذا.");
        E("hr_run_not_awaiting_confirmation", "This sync run isn't waiting for confirmation.", "تشغيل المزامنة هذا ليس بانتظار التأكيد.");
        E("hr_item_not_found", "We couldn't find that sync record.", "تعذّر العثور على سجل المزامنة هذا.");
        E("hr_item_not_failed", "Only failed records can be overridden.", "لا يمكن تعديل إلا السجلات الفاشلة.");
        E("manager_not_found", "Manager not found in directory.", "المدير غير موجود في الدليل.");
        E("protected_account", "This account is local or has administrative permissions, so HR and directory feeds can't change it.", "هذا الحساب محلي أو له صلاحيات إدارية، فلا تغيّره مزامنة الموارد البشرية أو الأدلة.");
        E("org_unit_not_found", "Organization unit not found.", "الوحدة التنظيمية غير موجودة.");
        E("user_not_found", "Person not found in EPMS.", "الشخص غير موجود في النظام.");
        E("file_not_found", "We couldn't find that file.", "تعذّر العثور على هذا الملف.");

        services.AddScoped<HrFileReader>();
        services.AddScoped<HrSourceService>();
        services.AddScoped<HrEffects>();
        services.AddScoped<ProtectedAccounts>();
        services.AddScoped<HrSyncService>();
        services.AddScoped<IHrSyncStatus>(sp => sp.GetRequiredService<HrSyncService>());
    }

    public void MapEndpoints(IEndpointRouteBuilder app, RouteGroupBuilder g)
    {
        g.MapGet("/hr-source", async (HrSourceService s, CancellationToken ct) => Results.Ok(new { source = await s.GetAsync(ct) })).WithName("GetHrSource");
        g.MapPut("/hr-source", async (HrSourceRequest body, HrSourceService s, CancellationToken ct) => Results.Ok(await s.PutAsync(body, ct))).WithName("PutHrSource");
        g.MapPost("/hr-source/test", async (HrSourceService s, CancellationToken ct) => Results.Ok(await s.TestAsync(ct))).WithName("TestHrSource");
        g.MapPost("/hr-sync/run", async (HrRunRequest? body, HrSyncService s, CancellationToken ct) =>
            Results.Accepted(null, await s.StartAsync(body ?? new HrRunRequest(null), ct))).WithName("RunHrSync");
        g.MapGet("/hr-sync/runs", async (string? cursor, int? limit, HrSyncService s, CancellationToken ct) => Results.Ok(await s.RunsAsync(cursor, limit, ct)))
            .WithName("ListHrSyncRuns");
        g.MapPost("/hr-sync/runs/{id:guid}/confirm", async (Guid id, HrSyncService s, CancellationToken ct) => Results.Ok(await s.ConfirmAsync(id, ct)))
            .WithName("ConfirmHrSyncRun");
        g.MapGet("/hr-sync/runs/{id:guid}/items", async (Guid id, string? @event, string? status, string? cursor, int? limit, HrSyncService s, CancellationToken ct) =>
            Results.Ok(await s.ItemsAsync(id, @event, status, null, null, cursor, limit, ct))).WithName("ListHrSyncRunItems");
        g.MapGet("/hr-sync/items", async (Guid? runId, string? @event, string? status, DateOnly? from, DateOnly? to, string? cursor, int? limit, HrSyncService s,
            CancellationToken ct) => Results.Ok(await s.ItemsAsync(runId, @event, status, from, to, cursor, limit, ct))).WithName("ListHrSyncItems");
        g.MapPost("/hr-sync/items/{id:guid}/override", async (Guid id, HrOverrideRequest body, HrSyncService s, CancellationToken ct) =>
            Results.Ok(await s.OverrideAsync(id, body, ct))).WithName("OverrideHrSyncItem");
        g.MapGet("/hr-sync/weekly", async (int? weeks, HrSyncService s, CancellationToken ct) => Results.Ok(new { weeks = await s.WeeklyAsync(weeks, ct) }))
            .WithName("GetHrSyncWeekly");
        g.MapGet("/hr-sync/status", async (HrSyncService s, IntAccess access, CancellationToken ct) =>
        {
            access.RequireManage();
            return Results.Ok(await s.GetAsync(ct));
        }).WithName("GetHrSyncStatus");
    }

    public void ScheduleJobs(IJobScheduler jobs) => jobs.RecurringPerTenant<HrScheduleJob>("int.hr-schedule", "*/15 * * * *");

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) =>
        tenant.Slug == "nour" ? HrSeed.SeedAsync(services, ct) : Task.CompletedTask;
}

/// <summary>§11 seed (nour): the SFTP "Workday export" source at 06:00, ten weeks of runs for the chart and the five mockup log rows.</summary>
internal static class HrSeed
{
    private static readonly int[] Joiners = [8, 12, 6, 10, 14, 9, 11, 7, 13, 12], Movers = [4, 3, 6, 2, 5, 4, 7, 3, 4, 7], Leavers = [2, 4, 3, 5, 2, 3, 4, 6, 2, 3];

    public static async Task SeedAsync(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<IntDbContext>();
        if (await db.HrSources.AnyAsync(ct)) return;
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var secrets = sp.GetRequiredService<SecretBox>();
        var users = sp.GetRequiredService<IUserDirectory>();
        var clock = sp.GetRequiredService<IClock>();
        var now = clock.UtcNow;
        // 06:00 Riyadh today (03:00 UTC); yesterday's run for the earlier rows.
        var today = new DateTimeOffset(now.UtcDateTime.Date.AddHours(3), TimeSpan.Zero);
        if (today > now) today = today.AddDays(-1);

        await uow.ExecuteAsync(async c =>
        {
            var source = new HrSource
            {
                Id = Guid.CreateVersion7(), Kind = HrSourceKinds.SftpCsv, Vendor = "Workday export", ScheduleCron = "0 6 * * *",
                Mapping = JsonSerializer.Serialize(HrFields.DefaultMapping),
                Config = new JsonObject { ["host"] = "sftp", ["port"] = 22, ["path"] = "/upload/workday/employees.csv", ["username"] = "epms" }.ToJsonString(),
                SecretEnc = await secrets.SealAsync(new Dictionary<string, string> { ["password"] = "epms-dev-sftp" }, c), SecretsSet = ["password"],
                Enabled = true, SafetyThresholdPct = 10, CreatedAt = now, UpdatedAt = now,
            };
            db.HrSources.Add(source);
            await uow.FlushAsync(c);
            // Ten weekly totals (oldest first) for the "Changes per week" chart; the last two weeks are the real runs below.
            for (var w = 0; w < 10; w++)
            {
                var at = today.AddDays(-7 * (9 - w) - 2);
                db.HrRuns.Add(new HrSyncRun
                {
                    Id = Guid.CreateVersion7(), SourceId = source.Id, Trigger = "schedule", SourceLabel = "SFTP CSV (Workday export)", StartedAt = at,
                    FinishedAt = at.AddMinutes(3), Status = HrRunStatus.Success, Records = 2460 + w * 2, Joiners = Joiners[w], Movers = Movers[w], Leavers = Leavers[w],
                });
            }
            var people = new Dictionary<string, Guid?>();
            foreach (var n in new[] { "Ahmed", "Mishal", "Maha", "Badr" })
                people[n] = (await users.FindAsync(n, 1, c)).FirstOrDefault()?.Id;
            var yesterday = new HrSyncRun
            {
                Id = Guid.CreateVersion7(), SourceId = source.Id, Trigger = "schedule", SourceLabel = "SFTP CSV (Workday export)", StartedAt = today.AddDays(-1),
                FinishedAt = today.AddDays(-1).AddMinutes(3), Status = HrRunStatus.Partial, Records = 2479, Joiners = 0, Movers = 0, Leavers = 1, Errors = 1,
            };
            var run = new HrSyncRun
            {
                Id = Guid.CreateVersion7(), SourceId = source.Id, Trigger = "schedule", SourceLabel = "SFTP CSV (Workday export)", StartedAt = today,
                FinishedAt = today.AddMinutes(4), Status = HrRunStatus.Success, Records = 2480, Joiners = 12, Movers = 7, Leavers = 3, Warnings = 1,
            };
            db.HrRuns.AddRange(yesterday, run);
            // Runs before their items: no EF navigations, so the foreign keys need an explicit flush.
            await uow.FlushAsync(c);
            var seq = 0;
            HrSyncItem Item(HrSyncRun r, string emp, string name, string evt, Guid? user, string effect, JsonObject p, string status, string? error = null,
                object? diff = null) => new()
            {
                Id = Guid.CreateVersion7(), RunId = r.Id, Seq = ++seq, EmployeeNo = emp, Name = name, UserId = user, Event = evt,
                Record = JsonSerializer.Serialize(new Dictionary<string, string>
                {
                    [HrFields.EmployeeNo] = emp, [HrFields.NameEn] = name,
                    [HrFields.Email] = name.ToLowerInvariant().Replace("al-", "al").Replace(' ', '.') + "@nour.example",
                }),
                Diff = JsonSerializer.Serialize(diff ?? new { }), EffectKey = effect, EffectParams = p.ToJsonString(), Status = status, ErrorCode = error,
                CreatedAt = r.StartedAt,
            };
            db.HrItems.AddRange(
                Item(run, "WD-10482", "Ahmed Al-Salem", JmlEvents.Join, people["Ahmed"], "onboarding_assigned", new JsonObject { ["count"] = 14, ["days"] = 14 }, HrItemStatus.Success),
                Item(run, "WD-09311", "Mishal Al-Enezi", JmlEvents.Move, people["Mishal"], "audience_updated", new JsonObject { ["count"] = 3, ["unit"] = "IT" },
                    HrItemStatus.Success, diff: new Dictionary<string, object> { [HrFields.OrgUnit] = new { from = "OPS", to = "IT" } }),
                Item(run, "WD-07120", "Maha Al-Tamimi", JmlEvents.Leave, people["Maha"], "access_removed", new JsonObject { ["count"] = 2 }, HrItemStatus.Success),
                Item(yesterday, "WD-05218", "Badr Al-Qahtani", JmlEvents.Leave, people["Badr"], "ownership_moved", new JsonObject { ["count"] = 3 }, HrItemStatus.Success),
                Item(yesterday, "WD-10477", "Yara Al-Otaibi", JmlEvents.Join, null, "manager_not_found", [], HrItemStatus.Failed, "manager_not_found"));
        }, ct);
    }
}
