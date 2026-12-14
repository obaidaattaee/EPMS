using Epms.Kernel.Data;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Workflow.Contracts;
using Epms.Modules.Workflow.Domain;
using Epms.Modules.Workflow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Workflow.Application;

/// <summary>
/// Seed (M08 §11), Nour tenant only and idempotent: the Security Architecture group, five templates with version history, the approvals already in
/// flight on the versions in review (WT-2291 on the Acceptable Use Policy v4.0 at Legal review, WT-2288 and WT-2295 on the IT standards), the
/// reviewers' comments on clauses 3.5 and 3.6, and Faisal's delegation to Turki for next week. Past SLA milestones are marked as handled so the
/// first sweep doesn't replay a fortnight of reminders.
/// </summary>
internal static class WfSeeder
{
    private static readonly Dictionary<string, string> Emails = new()
    {
        ["u03"] = "noura.alharbi@nour.example", ["u04"] = "faisal.alshehri@nour.example", ["u05"] = "reem.aldosari@nour.example",
        ["u06"] = "omar.alzahrani@nour.example", ["u12"] = "turki.alanazi@nour.example", ["u14"] = "yousef.almalki@nour.example",
        ["u19"] = "saad.alqarni@nour.example",
    };

    public static async Task SeedAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        if (tenant.Slug != "nour") return;
        var db = sp.GetRequiredService<WfDbContext>();
        var users = sp.GetRequiredService<IUserDirectory>();
        var people = new Dictionary<string, Guid>();
        foreach (var (handle, email) in Emails)
            if ((await users.FindAsync(email, 5, ct)).FirstOrDefault(u => u.Email.Equals(email, StringComparison.OrdinalIgnoreCase)) is { } u) people[handle] = u.Id;
        if (people.Count < Emails.Count) return; // the identity seed hasn't run

        var uow = sp.GetRequiredService<IUnitOfWork>();
        var now = sp.GetRequiredService<IClock>().UtcNow;

        // Security Architecture group: Faisal and Yousef review; Saad and Noura are members too, so SoD visibly removes them from their own drafts.
        var org = sp.GetRequiredService<IOrgDirectory>();
        var writer = sp.GetRequiredService<IOrgDirectoryWriter>();
        var group = (await org.GroupsAsync(ct)).FirstOrDefault(g => g.NameEn == "Security Architecture")?.Id
            ?? (await writer.UpsertGroupAsync(new NamedUpsert("Security Architecture", "البنية الأمنية", "manual"), ct)).Id;
        await writer.SetGroupMembersAsync(group, [people["u04"], people["u14"], people["u19"], people["u03"]], ct);

        static WfNode Step(string id, string en, string ar, AssigneeSpec who, int sla = 3, int? esc = 2, AssigneeSpec? fallback = null, string rule = Rules.Any) =>
            new() { Id = id, Kind = NodeKinds.Step, NameEn = en, NameAr = ar, Assignee = who, Fallback = fallback, SlaDays = sla, EscalateAfterDays = esc, Rule = rule };
        var unitHead = Step("unit_head", "Unit head review", "مراجعة رئيس الوحدة", new(AssigneeTypes.Head, Unit: "document"));
        var legal = Step("legal", "Legal review", "المراجعة القانونية", new(AssigneeTypes.Head, Unit: "LEG"), fallback: new(AssigneeTypes.Head, Unit: "EXE"));
        // Seeds never look roles up by key (SDC-23): compliance and risk steps go to the heads of those units.
        var complianceStep = Step("compliance_review", "Compliance review", "مراجعة الالتزام", new(AssigneeTypes.Head, Unit: "CMP"), sla: 3);
        var security = Step("security", "Security architecture review", "مراجعة البنية الأمنية", new(AssigneeTypes.Group, GroupId: group), sla: 3);
        var executive = Step("executive", "Executive approval", "الاعتماد التنفيذي", new(AssigneeTypes.Head, Unit: "EXE"), sla: 2, esc: 1);
        var ownerManager = Step("owner_manager", "Owner manager approval", "اعتماد مدير المالك", new(AssigneeTypes.Head, Unit: "owner"), sla: 3);
        var riskReview = Step("risk", "Risk review", "مراجعة المخاطر", new(AssigneeTypes.Head, Unit: "RSK"));
        var excOwner = Step("document_owner", "Document owner", "مالك الوثيقة", new(AssigneeTypes.Owner), fallback: new(AssigneeTypes.Head, Unit: "document"));
        var excCompliance = Step("compliance_officer", "Compliance officer", "مسؤول الالتزام", new(AssigneeTypes.Head, Unit: "CMP"), fallback: new(AssigneeTypes.Head, Unit: "EXE"));
        var excCio = Step("cio", "CIO (high risk)", "مدير التقنية (مخاطر عالية)", new(AssigneeTypes.Head, Unit: "IT"), sla: 2, fallback: new(AssigneeTypes.Head, Unit: "EXE"));
        var parallel = new WfNode
        {
            Id = "compliance_security", Kind = NodeKinds.Parallel, NameEn = "Compliance and security", NameAr = "الالتزام والأمن", Rule = Rules.All,
            Branches = [complianceStep, security],
        };
        var highRisk = new WfNode
        {
            Id = "if_high_risk", Kind = NodeKinds.Condition, NameEn = "High risk?", NameAr = "مخاطر عالية؟",
            Condition = new ConditionSpec("risk_rating", "eq", "high"), Yes = [riskReview], No = [],
        };

        (string Key, string En, string Ar, int Priority, Selector Sel, string Restart, bool Fast, string Kind, WfGraph[] History)[] templates =
        [
            ("policy-major", "Policy — major change", "السياسات — تغيير جوهري", 50, new Selector(DocTypes: ["POL"], ChangeClasses: ["major", "editorial"]),
                RestartFrom.First, false, SubjectKinds.DocumentVersion,
                [new([unitHead, legal, executive]), new([unitHead, legal, complianceStep, executive]), new([unitHead, legal, parallel, highRisk, executive])]),
            ("standard-procedure", "Standard / procedure", "المعايير والإجراءات", 50, new Selector(DocTypes: ["STD", "PRC", "GDL"]), RestartFrom.ReturningStep, false,
                SubjectKinds.DocumentVersion, [new([security, unitHead]), new([security, complianceStep, unitHead])]),
            ("light-minor", "Light — minor change", "مسار مختصر — تغيير طفيف", 40, new Selector(ChangeClasses: ["minor"]), RestartFrom.First, false,
                SubjectKinds.DocumentVersion, [new([ownerManager, complianceStep])]),
            ("fast-track", "Fast-track — regulatory", "المسار العاجل — متطلب تنظيمي", 10, new Selector(FastTrack: true), RestartFrom.First, true,
                SubjectKinds.DocumentVersion, [new([unitHead with { SlaDays = 1, EscalateAfterDays = 1 }, legal with { SlaDays = 1, EscalateAfterDays = 1 }, executive with { SlaDays = 1 }])]),
            // M14 routing (§11): low → owner; medium → owner + Compliance; high/critical → owner + Compliance + CIO. M14's routing rules pick
            // the template by id; the selectors only document intent. The owner step falls back to the document's unit head (SoD, BR-09).
            ("exception-low", "Exception — low risk", "الاستثناءات — مخاطر منخفضة", 60, new Selector(RiskMax: 4), RestartFrom.First, false, SubjectKinds.Exception,
                [new([excOwner])]),
            ("exception-medium", "Exception — medium risk", "الاستثناءات — مخاطر متوسطة", 55, new Selector(RiskMin: 5, RiskMax: 9), RestartFrom.First, false,
                SubjectKinds.Exception, [new([excOwner, excCompliance])]),
            ("exception-high-risk", "Exception — high risk", "الاستثناءات — مخاطر عالية", 50, new Selector(RiskMin: 10), RestartFrom.First, false, SubjectKinds.Exception,
                [new([ownerManager, complianceStep]), new([excOwner, excCompliance, excCio])]),
        ];

        var reem = people["u05"];
        if (!await db.Templates.AnyAsync(ct))
        await uow.ExecuteAsync(_ =>
        {
            foreach (var (t, ti) in templates.Select((t, i) => (t, i)))
            {
                var current = t.History[^1];
                var template = new WfTemplate
                {
                    Id = Guid.CreateVersion7(), Key = t.Key, NameEn = t.En, NameAr = t.Ar, SubjectKind = t.Kind, Status = TemplateStatuses.Active,
                    CurrentVersion = t.History.Length, Priority = t.Priority, DraftGraph = current.ToJson(), DraftSelector = t.Sel.ToJson(), DraftRestartFrom = t.Restart,
                    DraftFastTrack = t.Fast, DraftDirty = false, UpdatedAt = now.AddDays(-20 + ti), UpdatedBy = reem,
                };
                db.Templates.Add(template);
                for (var v = 0; v < t.History.Length; v++)
                    db.TemplateVersions.Add(new TemplateVersion
                    {
                        Id = Guid.CreateVersion7(), TemplateId = template.Id, Version = v + 1, NameEn = t.En, NameAr = t.Ar, Graph = t.History[v].ToJson(),
                        Selector = t.Sel.ToJson(), RestartFrom = t.Restart, FastTrack = t.Fast, PublishedAt = now.AddDays(-20 + ti - (t.History.Length - 1 - v) * 90),
                        PublishedBy = reem,
                    });
            }
            return Task.CompletedTask;
        }, ct);

        // Faisal is away next week; Turki (an approver) covers his approvals.
        var calendar = sp.GetRequiredService<ITenantCalendar>();
        await calendar.GetAsync(ct);
        var tz = calendar.TimeZone;
        var today = calendar.Today;
        var nextSunday = today.AddDays(((int)DayOfWeek.Sunday - (int)today.DayOfWeek + 7) % 7 is 0 ? 7 : ((int)DayOfWeek.Sunday - (int)today.DayOfWeek + 7) % 7);
        if (!await db.Delegations.AnyAsync(ct))
        await uow.ExecuteAsync(_ =>
        {
            db.Delegations.Add(new Delegation
            {
                Id = Guid.CreateVersion7(), FromUser = people["u04"], ToUser = people["u12"], StartsOn = nextSunday, EndsOn = nextSunday.AddDays(4),
                Note = "Annual leave", CreatedBy = people["u04"], CreatedAt = now.AddDays(-1),
            });
            return Task.CompletedTask;
        }, ct);

        // Approvals in flight on the versions already in review (M04/M05 seed).
        var docs = sp.GetRequiredService<IVersionQueries>();
        var catalogue = sp.GetRequiredService<Lib.Contracts.IDocumentCatalogue>();
        var engine = sp.GetRequiredService<ApprovalEngine>();
        DateTimeOffset At(int month, int day, int hour) =>
            new DateTimeOffset(new DateTime(2026, month, day, hour, 0, 0), tz.GetUtcOffset(new DateTime(2026, month, day))).ToUniversalTime();
        if (await db.Instances.AnyAsync(ct)) return;

        async Task SeedInstanceAsync(string code, (long Number, string Handle)[] numbers, DateTimeOffset started, (string Handle, DateTimeOffset At)[] approvals,
            (string Clause, string Handle, string Body, DateTimeOffset At)[] comments)
        {
            var doc = await catalogue.GetByCodeAsync(code, ct);
            if (doc is null) return;
            var version = (await docs.ListAsync(doc.Id, ct)).FirstOrDefault(v => v.Status == "in_review");
            if (version is null) return;
            await uow.ExecuteAsync(async c =>
            {
                var started_ = await engine.StartCoreAsync(SubjectKinds.DocumentVersion, version.Id, new StartOptions(), DateOnly.FromDateTime(now.AddDays(30).UtcDateTime), null, c);
                await db.SaveChangesAsync(c);
                var instance = await db.Instances.FirstAsync(i => i.Id == started_.InstanceId, c);
                instance.StartedAt = started;
                var stamp = started;
                foreach (var (handle, at) in approvals)
                {
                    var open = await db.Tasks.Where(t => t.InstanceId == instance.Id && t.Status == TaskStatuses.Open).ToListAsync(c);
                    var mine = open.First(t => t.AssigneeId == people[handle]);
                    await StampAsync(open, stamp, c);
                    await engine.SeedApproveAsync(mine.Id, people[handle], at, null, c);
                    stamp = at;
                }
                var current = await db.Tasks.Where(t => t.InstanceId == instance.Id && t.Status == TaskStatuses.Open).ToListAsync(c);
                await StampAsync(current, stamp, c);
                foreach (var (number, handle) in numbers)
                    if (current.FirstOrDefault(t => t.AssigneeId == people[handle]) is { } t) t.Number = number;
                foreach (var run in await db.StepRuns.Where(r => r.InstanceId == instance.Id).ToListAsync(c))
                {
                    if (run.StartedAt is not null) run.StartedAt = run.Status == StepStatuses.Active ? stamp : started;
                    if (run.Status == StepStatuses.Active) run.DueAt = current.Max(t => t.DueAt);
                    if (run.CompletedAt is not null) run.CompletedAt = stamp;
                }
                foreach (var (clause, handle, body, at) in comments)
                    db.Comments.Add(new WfComment { Id = Guid.CreateVersion7(), InstanceId = instance.Id, ClauseKey = clause, AuthorId = people[handle], Body = body, CreatedAt = at });
                await db.SaveChangesAsync(c);
                // Milestones already behind us count as handled (the seed doesn't replay old reminders).
                foreach (var t in current)
                    foreach (var m in SlaMath.Milestones(SlaMath.LocalDay(t.DueAt!.Value, tz), 2, 3, calendar.IsWorkingDay).Where(m => m.Day <= today))
                        db.SlaMarks.Add(new SlaMark { TaskId = t.Id, Milestone = m.Key, At = now });
            }, ct);
        }

        async Task StampAsync(IEnumerable<WfTask> tasks, DateTimeOffset created, CancellationToken c)
        {
            foreach (var t in tasks)
            {
                var run = await db.StepRuns.AsNoTracking().FirstAsync(r => r.Id == t.StepRunId, c);
                var unit = ApprovalEngine.Units(run).FirstOrDefault(u => u.Id == t.UnitNodeId);
                t.CreatedAt = created;
                t.DueAt = SlaMath.EndOfDay(SlaMath.DueDay(SlaMath.LocalDay(created, tz), unit?.SlaDays ?? 3, calendar.IsWorkingDay), tz);
            }
            await db.SaveChangesAsync(c);
        }

        await SeedInstanceAsync("POL-IT-0012", [(2291, "u04")], At(11, 28, 9), [("u14", At(11, 30, 11))],
        [
            ("c3-5", "u04", "3.5 should define \"generative AI tools\" so browser extensions with AI features are covered too.", At(12, 1, 10)),
            ("c3-6", "u04", "3.6 asks for a report within 24 hours, but the incident procedure says 1 hour. Please align them.", At(12, 1, 10)),
        ]);
        await SeedInstanceAsync("STD-IT-0010", [(2288, "u04"), (2289, "u14")], At(11, 24, 10), [], []);
        await SeedInstanceAsync("STD-IT-0011", [(2295, "u06")], At(11, 30, 9), [("u04", At(12, 2, 13))], []);
    }
}
