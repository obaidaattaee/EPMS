using System.Text.Json;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Application;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Adm.Domain;
using Epms.Modules.Iam.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Adm.Infrastructure;

/// <summary>
/// Idempotent per-tenant seed (M02 §11). Every tenant gets the document setup, classifications, calendar, reminder rules and
/// branding defaults. "nour" also gets the demo org chart, metadata fields, tags, ID counters and a short configuration history.
/// Each seeded object gets a first config version ("Initial configuration") so its first edit can be compared and rolled back.
/// </summary>
internal static class AdmSeeder
{
    private const string SeedActor = "system:seed";

    public static async Task SeedAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AdmDbContext>();
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var audit = sp.GetRequiredService<IAuditWriter>();
        var users = sp.GetRequiredService<IUserDirectory>();
        var userOrg = sp.GetRequiredService<IUserOrgCache>();
        var now = sp.GetRequiredService<IClock>().UtcNow;
        var demo = tenant.Slug == "nour";

        await uow.ExecuteAsync(async c =>
        {
            var history = new HistoryWriter(db, now.AddDays(-120));
            if (!await db.DocumentTypes.AnyAsync(c))
            {
                SeedDocumentSetup(db, history, now);
                SeedTimeRules(db, history, now, demo);
                if (!await db.Brandings.AnyAsync(c))
                {
                    var b = new BrandingSettings
                    {
                        WatermarkTextEn = "Controlled copy", WatermarkTextAr = "نسخة مضبوطة",
                        ExportFooterEn = demo ? "Uncontrolled when printed · Nour Holding Co." : "Uncontrolled when printed",
                        ExportFooterAr = demo ? "غير مضبوطة عند الطباعة · شركة نور القابضة" : "غير مضبوطة عند الطباعة",
                        UpdatedBy = SeedActor, UpdatedAt = now,
                    };
                    db.Brandings.Add(b);
                    if (!demo) history.Add(ConfigAreas.Branding, "branding", Branding(b));
                }
                audit.Record("adm.config.seeded", "adm.tenant", tenant.Slug, after: new { tenant = tenant.Slug });
            }

            if (demo && !await db.OrgUnits.AnyAsync(c))
            {
                var byEmail = new Dictionary<string, UserSummary>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in DemoEmails)
                    if ((await users.FindAsync(e, 5, c)).FirstOrDefault(u => u.Email.Equals(e, StringComparison.OrdinalIgnoreCase)) is { } u) byEmail[e] = u;
                await SeedDemoOrgAsync(db, history, userOrg, byEmail, now, c);
                SeedDemoMetadata(db, history, now);
                SeedDemoHistory(db, history, byEmail, now);
                await db.Database.ExecuteSqlRawAsync("""
                    INSERT INTO adm.id_counter (tenant_id, type_code, scope_key, last_value) VALUES (kernel.current_tenant(), 'POL', 'IT', 15)
                    ON CONFLICT (tenant_id, type_code, scope_key) DO NOTHING
                    """, c);
                audit.Record("adm.demo.seeded", "adm.tenant", tenant.Slug, after: new { units = Units.Length, tags = Tags.Length });
            }
        }, ct);
    }

    // ── Every tenant ──

    private static readonly (string Code, string En, string Ar, string Icon, string Pattern, string[] Parents, int Review, string Wf, string WfMinor, int Retention, bool Attest)[] Types =
    [
        ("POL", "Policy", "سياسة", "shield-check", "POL-{DEPT}-{####}", [], 12, "wf1", "wf2", 10, true),
        ("STD", "Standard", "معيار", "ruler", "STD-{DEPT}-{####}", ["POL"], 24, "wf2", "wf3", 10, true),
        ("PRC", "Procedure", "إجراء", "list-ordered", "PRC-{DEPT}-{####}", ["STD", "POL"], 24, "wf2", "wf3", 7, false),
        ("GDL", "Guideline", "دليل إرشادي", "compass", "GDL-{DEPT}-{####}", ["PRC", "STD", "POL"], 36, "wf3", "wf3", 5, false),
        ("FRM", "Form", "نموذج", "file-input", "FRM-{DEPT}-{####}", ["PRC", "POL"], 36, "wf3", "wf3", 5, false),
    ];

    private static readonly (string Key, string En, string Ar, string Icon, string Tone)[] Categories =
    [
        ("sec", "Information Security", "أمن المعلومات", "shield", "t-navy"),
        ("hr", "Human Resources", "الموارد البشرية", "users", "t-teal"),
        ("fin", "Finance", "المالية", "landmark", "t-gold"),
        ("leg", "Legal & Ethics", "القانون والأخلاقيات", "scale", "t-violet"),
        ("hs", "Health & Safety", "الصحة والسلامة", "hard-hat", "t-amber"),
        ("prc", "Procurement", "المشتريات", "shopping-cart", "t-sky"),
        ("priv", "Data Privacy", "خصوصية البيانات", "fingerprint", "t-rose"),
        ("ops", "Operations & Risk", "العمليات والمخاطر", "activity", "t-green"),
    ];

    private static void SeedDocumentSetup(AdmDbContext db, HistoryWriter history, DateTimeOffset now)
    {
        var sort = 10;
        foreach (var t in Types)
        {
            var row = new DocumentType
            {
                Id = Guid.CreateVersion7(), Code = t.Code, NameEn = t.En, NameAr = t.Ar, Icon = t.Icon, IdPattern = t.Pattern, ParentTypeCodes = [.. t.Parents],
                WorkflowTemplateId = t.Wf, WorkflowTemplateMinorId = t.WfMinor, ReviewMonths = t.Review, RetentionYears = t.Retention,
                PublishRule = t.Code == "POL" ? PublishRules.AllTranslationsCurrent : PublishRules.MasterOnlyWithBanner, AttestationDefault = t.Attest,
                Sort = sort, CreatedAt = now, UpdatedAt = now,
            };
            sort += 10;
            db.DocumentTypes.Add(row);
            history.Add(ConfigAreas.DocTypes, row.Code, new TypeSnapshot(row.Code, row.NameEn, row.NameAr, row.Icon, row.IdPattern, row.ParentTypeCodes,
                row.ContentTemplateId, row.WorkflowTemplateId, row.WorkflowTemplateMinorId, row.ReviewMonths, row.RetentionYears, row.PublishRule,
                row.PriorVersionsVisible, row.HrDisciplinaryLink, row.AttestationDefault, row.Active));
        }

        sort = 10;
        foreach (var c in Categories)
        {
            var row = new Category { Id = Guid.CreateVersion7(), Key = c.Key, NameEn = c.En, NameAr = c.Ar, Icon = c.Icon, Tone = c.Tone, Sort = sort, CreatedAt = now, UpdatedAt = now };
            sort += 10;
            db.Categories.Add(row);
            history.Add(ConfigAreas.Taxonomy, $"category:{row.Key}", new CategorySnapshot(row.Key, row.NameEn, row.NameAr, row.Icon, row.Tone, row.Sort, row.Active));
        }

        Classification[] classes =
        [
            new() { Key = "public", LabelEn = "Public", LabelAr = "عام", DescriptionEn = "Anyone, including the public portal if approved",
                DescriptionAr = "الجميع، بما في ذلك البوابة العامة إن اعتُمدت", PublicUrlAllowed = true, Sort = 1 },
            new() { Key = "internal", LabelEn = "Internal", LabelAr = "داخلي", DescriptionEn = "All employees and assigned externals",
                DescriptionAr = "جميع الموظفين والخارجيين المُسندين", Watermark = true, Sort = 2 },
            new() { Key = "confidential", LabelEn = "Confidential", LabelAr = "سري", DescriptionEn = "Need-to-know audiences; reads are logged",
                DescriptionAr = "جماهير الحاجة للمعرفة؛ تُسجّل القراءات", Watermark = true, ReadLogged = true, NoEmailContent = true, Sort = 3 },
            new() { Key = "restricted", LabelEn = "Restricted", LabelAr = "مقيّد", DescriptionEn = "Only explicitly assigned users or groups",
                DescriptionAr = "المستخدمون أو المجموعات المحددون صراحةً فقط", Watermark = true, ReadLogged = true, NoEmailContent = true, ExplicitAssignment = true, Sort = 4 },
        ];
        foreach (var c in classes)
        {
            db.Classifications.Add(c);
            history.Add(ConfigAreas.Taxonomy, $"classification:{c.Key}", new ClassificationSnapshot(c.Key, c.LabelEn, c.LabelAr, c.DescriptionEn, c.DescriptionAr,
                c.PublicUrlAllowed, c.Watermark, c.ReadLogged, c.NoEmailContent, c.ExplicitAssignment));
        }
    }

    /// <summary>BR-06..09, BR-12, BR-17 defaults, exactly as reminders.html shows them.</summary>
    internal static readonly (string Kind, ReminderStep[] Steps, int? Repeat, int? Due, bool Working, int? MaxMonths)[] Policies =
    [
        (ReminderKinds.Attestation, [S(-3, "remind", "assignee"), S(0, "remind", "assignee"), S(7, "escalate", "line_manager"), S(14, "escalate", "department_head")], 3, 14, false, null),
        (ReminderKinds.Review, [S(-90, "remind", "owner"), S(-60, "remind", "owner"), S(-30, "remind", "owner"), S(0, "remind", "owner"), S(15, "escalate", "department_head")], null, null, false, null),
        (ReminderKinds.ApprovalSla, [S(-3, "remind", "assignee"), S(0, "remind", "assignee"), S(2, "escalate", "assignee_manager")], null, 5, true, null),
        (ReminderKinds.ExceptionExpiry, [S(-30, "remind", "requester"), S(0, "flag", "register_flag")], null, null, false, 12),
        (ReminderKinds.OwnershipTransfer, [S(-2, "remind", "owner"), S(0, "remind", "owner"), S(1, "escalate", "department_head")], null, 5, true, null),
    ];

    private static ReminderStep S(int offset, string action, string target) => new(offset, "due", action, target);

    private static readonly (string En, string Ar, DateOnly From, DateOnly To)[] Holidays2027 =
    [
        ("Founding Day", "يوم التأسيس", new(2027, 2, 22), new(2027, 2, 22)),
        ("Eid al-Fitr", "عيد الفطر", new(2027, 3, 20), new(2027, 3, 23)),
        ("Eid al-Adha", "عيد الأضحى", new(2027, 5, 26), new(2027, 5, 29)),
        ("National Day", "اليوم الوطني", new(2027, 9, 23), new(2027, 9, 23)),
    ];

    private static void SeedTimeRules(AdmDbContext db, HistoryWriter history, DateTimeOffset now, bool demo)
    {
        var cal = new CalendarSettings { UpdatedBy = SeedActor, UpdatedAt = now };
        db.Calendars.Add(cal);
        foreach (var h in Holidays2027)
            db.Holidays.Add(new Holiday { Id = Guid.CreateVersion7(), NameEn = h.En, NameAr = h.Ar, DateFrom = h.From, DateTo = h.To, Year = h.From.Year, CreatedAt = now });
        history.Add(ConfigAreas.Calendar, "calendar", new CalendarSnapshot(cal.TimeZone, WorkingCalendar.DaysOf(cal.WorkingDays).Select(d => (int)d).ToList(), cal.Display,
            Holidays2027.Select(h => new HolidaySnapshot(h.En, h.Ar, h.From, h.To, false)).ToList()));
        foreach (var p in Policies)
        {
            db.ReminderPolicies.Add(new ReminderPolicyRow
            {
                Kind = p.Kind, Steps = JsonSerializer.Serialize(p.Steps, ConfigHistory.Json), RepeatEveryDays = p.Repeat, DefaultDueDays = p.Due,
                CountWorkingDays = p.Working, MaxMonths = p.MaxMonths, UpdatedBy = SeedActor, UpdatedAt = now,
            });
            // The demo tenant gets a longer attestation history instead (see SeedDemoHistory).
            if (!(demo && p.Kind == ReminderKinds.Attestation))
                history.Add(ConfigAreas.Reminders, p.Kind, new PolicySnapshot(p.Steps, p.Repeat, p.Due, p.Working, p.MaxMonths));
        }
    }

    // ── Demo tenant ──

    private static readonly (string Code, string En, string Ar, string? HeadEmail, int Sort)[] Units =
    [
        ("EXE", "Executive Office", "المكتب التنفيذي", "ibrahim.alnasser@nour.example", 10),
        ("FIN", "Finance", "المالية", "khalid.alotaibi@nour.example", 20),
        ("HR", "Human Resources", "الموارد البشرية", "turki.alanazi@nour.example", 30),
        ("IT", "Information Technology", "تقنية المعلومات", "yousef.almalki@nour.example", 40),
        ("LEG", "Legal", "الشؤون القانونية", "faisal.alshehri@nour.example", 50),
        ("CMP", "Compliance", "الالتزام", "omar.alzahrani@nour.example", 60),
        ("OPS", "Operations", "العمليات", "nawaf.albishi@nour.example", 70),
        ("PRC", "Procurement", "المشتريات", "hamad.alyami@nour.example", 80),
        ("SAL", "Sales", "المبيعات", "rakan.alharthi@nour.example", 90),
        ("MKT", "Marketing", "التسويق", "waleed.alshahrani@nour.example", 100),
        ("RSK", "Risk Management", "إدارة المخاطر", "sultan.aldossary@nour.example", 110),
        ("CC", "Customer Care", "خدمة العملاء", "ziyad.almansour@nour.example", 120),
    ];

    private const string Reem = "reem.aldosari@nour.example", Abdullah = "abdullah.almutairi@nour.example";
    private static readonly string[] FinanceApprovers = ["khalid.alotaibi@nour.example", "mona.alshammari@nour.example", "ruba.alkhalidi@nour.example"];

    private static IEnumerable<string> DemoEmails =>
        Units.Select(u => u.HeadEmail!).Concat(FinanceApprovers).Append(Reem).Append(Abdullah).Distinct();

    private static readonly (string En, string Ar, string City, int Weight)[] Locations =
    [
        ("Riyadh HQ", "المقر الرئيسي - الرياض", "Riyadh", 1620), ("Jeddah", "جدة", "Jeddah", 482), ("Dammam", "الدمام", "Dammam", 310), ("Remote", "عن بعد", "", 68),
    ];

    private static readonly (string En, string Ar)[] Titles =
        [("Accountant", "محاسب"), ("Engineer", "مهندس"), ("Manager", "مدير"), ("Specialist", "أخصائي"), ("Agent", "وكيل خدمة"), ("Director", "مدير إدارة")];

    private static async Task SeedDemoOrgAsync(AdmDbContext db, HistoryWriter history, IUserOrgCache userOrg, Dictionary<string, UserSummary> byEmail,
        DateTimeOffset now, CancellationToken ct)
    {
        var root = Units[0];
        var rows = new List<OrgUnit>();
        foreach (var u in Units)
            rows.Add(new OrgUnit
            {
                Id = Guid.CreateVersion7(), Code = u.Code, NameEn = u.En, NameAr = u.Ar, Sort = u.Sort, Source = OrgSources.Hr, CreatedAt = now, UpdatedAt = now,
                HeadUserId = u.HeadEmail is { } e && byEmail.TryGetValue(e, out var head) ? head.Id : null,
            });
        var rootId = rows[0].Id;
        foreach (var r in rows.Skip(1)) r.ParentId = rootId;
        db.OrgUnits.AddRange(rows);
        foreach (var r in rows)
        {
            history.Add(ConfigAreas.Org, $"unit:{r.Code}", new UnitSnapshot(r.Code, r.NameEn, r.NameAr, r.Code == root.Code ? null : root.Code, r.HeadUserId, true, r.Sort));
            await userOrg.RefreshUnitAsync(new OrgUnitRef(r.Id, r.Code, r.NameEn, r.NameAr), ct);
        }

        var locations = Locations.Select(l => new Location
        {
            Id = Guid.CreateVersion7(), NameEn = l.En, NameAr = l.Ar, City = l.City.Length > 0 ? l.City : null, Country = l.City.Length > 0 ? "SA" : null,
            TimeZone = l.City.Length > 0 ? "Asia/Riyadh" : null, Source = OrgSources.Hr, CreatedAt = now, UpdatedAt = now,
        }).ToList();
        db.Locations.AddRange(locations);
        foreach (var l in locations)
            history.Add(ConfigAreas.Org, $"location:{l.Id}", new NamedSnapshot(l.NameEn, l.NameAr, l.City, l.Country, l.TimeZone, true));

        foreach (var t in Titles)
        {
            var row = new JobTitle { Id = Guid.CreateVersion7(), NameEn = t.En, NameAr = t.Ar, Source = OrgSources.Hr, CreatedAt = now, UpdatedAt = now };
            db.JobTitles.Add(row);
            history.Add(ConfigAreas.Org, $"title:{row.Id}", new NamedSnapshot(row.NameEn, row.NameAr, null, null, null, true));
        }

        var heads = rows.Where(r => r.HeadUserId != null).Select(r => r.HeadUserId!.Value).Distinct().ToList();
        var approvers = FinanceApprovers.Where(byEmail.ContainsKey).Select(e => byEmail[e].Id).ToList();
        (string En, string Ar, string Kind, GroupRule? Rule, List<Guid> Members)[] groups =
        [
            ("IT contractors", "متعاقدو التقنية", GroupKinds.Dynamic, new GroupRule(["IT"], null, null, [UserEmploymentTypes.Of(UserEmployment.External)]), []),
            ("People managers", "المدراء", GroupKinds.Static, null, heads),
            ("Finance approvers", "معتمدو المالية", GroupKinds.Static, null, approvers),
            ("Interns", "المتدربون", GroupKinds.Dynamic, new GroupRule(null, null, null, [UserEmploymentTypes.Of(UserEmployment.Intern)]), []),
            ("Field staff", "الموظفون الميدانيون", GroupKinds.Dynamic, new GroupRule(["OPS", "CC"], null, null, null), []),
        ];
        foreach (var g in groups)
        {
            var row = new Group
            {
                Id = Guid.CreateVersion7(), NameEn = g.En, NameAr = g.Ar, Kind = g.Kind, Source = OrgSources.Hr, CreatedAt = now, UpdatedAt = now,
                Rule = g.Rule is null ? null : JsonSerializer.Serialize(g.Rule, ConfigHistory.Json),
            };
            db.Groups.Add(row);
            foreach (var m in g.Members) db.GroupMembers.Add(new GroupMember { GroupId = row.Id, UserId = m, AddedAt = now, AddedBy = SeedActor });
            history.Add(ConfigAreas.Org, $"group:{row.Id}", new GroupSnapshot(row.NameEn, row.NameAr, row.Kind, g.Rule, g.Members.OrderBy(x => x).ToList(), true));
        }
        await db.SaveChangesAsync(ct);
        await userOrg.AssignLocationsWhereMissingAsync(locations.Zip(Locations, (row, l) => (row.Id, l.Weight)).ToList(), ct);
    }

    internal static readonly string[] Tags = ["remote-work", "mfa", "vendors", "ai", "cloud", "travel", "gifts", "privacy", "incident", "onboarding", "ramadan-hours", "payments"];

    private static void SeedDemoMetadata(AdmDbContext db, HistoryWriter history, DateTimeOffset now)
    {
        MetadataOption[] processes =
        [
            new("procure_to_pay", "Procure to pay", "من الشراء إلى الدفع"), new("record_to_report", "Record to report", "من التسجيل إلى التقرير"),
            new("hire_to_retire", "Hire to retire", "من التوظيف إلى التقاعد"), new("order_to_cash", "Order to cash", "من الطلب إلى التحصيل"),
        ];
        MetadataOption[] risk = [new("low", "Low", "منخفض"), new("medium", "Medium", "متوسط"), new("high", "High", "مرتفع"), new("critical", "Critical", "حرج")];
        (string Key, string En, string Ar, string Type, MetadataOption[] Options, bool Required, string[] Types)[] fields =
        [
            ("regulatory_reference", "Regulatory reference", "المرجع التنظيمي", MetadataFieldTypes.Text, [], true, ["POL", "STD"]),
            ("business_process", "Business process", "العملية التشغيلية", MetadataFieldTypes.SingleSelect, processes, false, ["PRC"]),
            ("risk_rating", "Risk rating", "تصنيف المخاطر", MetadataFieldTypes.SingleSelect, risk, true, ["POL", "STD", "PRC"]),
            ("approver_committee", "Approver committee", "لجنة الاعتماد", MetadataFieldTypes.User, [], false, ["POL"]),
            ("applies_from", "Applies from date", "يسري من تاريخ", MetadataFieldTypes.Date, [], false, []),
        ];
        var sort = 10;
        foreach (var f in fields)
        {
            var row = new MetadataField
            {
                Id = Guid.CreateVersion7(), Key = f.Key, LabelEn = f.En, LabelAr = f.Ar, Type = f.Type, Options = JsonSerializer.Serialize(f.Options, ConfigHistory.Json),
                Required = f.Required, AppliesToTypeCodes = [.. f.Types], Sort = sort, CreatedAt = now, UpdatedAt = now,
            };
            sort += 10;
            db.MetadataFields.Add(row);
            history.Add(ConfigAreas.Metadata, row.Key, new FieldSnapshot(row.Key, row.LabelEn, row.LabelAr, null, null, row.Type, f.Options, row.Required,
                row.AppliesToTypeCodes, row.Sort, true));
        }
        foreach (var t in Tags) db.Tags.Add(new Tag { Id = Guid.CreateVersion7(), Value = t, CreatedAt = now, CreatedBy = SeedActor });
        history.Add(ConfigAreas.Taxonomy, "tags", new TagsSnapshot(Tags.Order().ToList()));
    }

    /// <summary>
    /// The five recent changes config-history.html shows. Attestation reminders start at v12 (escalations +10/+21) and v13
    /// (+7/+14, the live rule), so the demo edit becomes v14 and rolling it back creates v15 (M02-US-10).
    /// </summary>
    private static void SeedDemoHistory(AdmDbContext db, HistoryWriter history, Dictionary<string, UserSummary> byEmail, DateTimeOffset now)
    {
        var reem = byEmail.GetValueOrDefault(Reem);
        var abdullah = byEmail.GetValueOrDefault(Abdullah);
        var att = Policies[0];
        var older = new PolicySnapshot([S(-3, "remind", "assignee"), S(0, "remind", "assignee"), S(10, "escalate", "line_manager"), S(21, "escalate", "department_head")],
            att.Repeat, att.Due, att.Working, att.MaxMonths);
        history.Put(ConfigAreas.Reminders, ReminderKinds.Attestation, 12, older, "Attestation reminders updated", "تحديث قواعد التذكير", now.AddDays(-60), reem);
        history.Put(ConfigAreas.Reminders, ReminderKinds.Attestation, 13, new PolicySnapshot(att.Steps, att.Repeat, att.Due, att.Working, att.MaxMonths),
            "Reminder rules updated", "تحديث قواعد التذكير", now.AddHours(-2), reem);

        history.Put(ConfigAreas.Security, "sso.entra", 8, new { certThumbprint = "7A:3F…91", certExpires = "2026-12-20" },
            "SSO certificate added", "إضافة شهادة الدخول الموحّد", now.AddDays(-200), abdullah, restorable: false);
        history.Put(ConfigAreas.Security, "sso.entra", 9, new { certThumbprint = "C2:08…4E", certExpires = "2027-08-14" },
            "SSO certificate rotated", "تدوير شهادة الدخول الموحّد", now.AddDays(-3), abdullah, restorable: false);

        history.Put(ConfigAreas.Workflow, "policy_major", 2, new { steps = new[] { "owner_manager (3d)", "legal_review (3d)", "compliance_signoff (2d)" } },
            "Workflow \"Policy — major\" v2", "المسار \"سياسة — جوهري\" الإصدار 2", new DateTimeOffset(2026, 8, 3, 9, 0, 0, TimeSpan.Zero), reem, restorable: false);
        history.Put(ConfigAreas.Workflow, "policy_major", 3,
            new { steps = new[] { "owner_manager (3d)", "security_review (parallel)", "legal_review (3d)", "compliance_signoff (2d)" } },
            "Workflow \"Policy — major\" v3", "المسار \"سياسة — جوهري\" الإصدار 3", new DateTimeOffset(2026, 11, 12, 10, 30, 0, TimeSpan.Zero), reem, restorable: false);

        var brand = db.Brandings.Local.First();
        history.Put(ConfigAreas.Branding, "branding", 3, Branding(brand) with { PrimaryColor = "#0F766E" }, "Branding set up", "إعداد الهوية البصرية",
            new DateTimeOffset(2026, 6, 1, 8, 0, 0, TimeSpan.Zero), abdullah);
        history.Put(ConfigAreas.Branding, "branding", 4, Branding(brand), "Branding colours changed", "تغيير ألوان الهوية",
            new DateTimeOffset(2026, 10, 2, 11, 15, 0, TimeSpan.Zero), abdullah);

        history.Put(ConfigAreas.Ai, "features", 5, new { quizGeneration = true }, "AI features set up", "إعداد ميزات الذكاء الاصطناعي",
            new DateTimeOffset(2026, 7, 20, 9, 0, 0, TimeSpan.Zero), abdullah, restorable: false);
        history.Put(ConfigAreas.Ai, "features", 6, new { quizGeneration = false }, "AI quiz generation disabled", "إيقاف توليد الاختبارات",
            new DateTimeOffset(2026, 9, 18, 14, 0, 0, TimeSpan.Zero), abdullah, restorable: false);
    }

    private static BrandingSnapshot Branding(BrandingSettings b) => new(b.LogoFileId, b.PrimaryColor, b.FontLatin, b.FontArabic, b.WatermarkTextEn,
        b.WatermarkTextAr, b.ExportFooterEn, b.ExportFooterAr);

    /// <summary>Adds seed config versions directly (the handlers would stamp the seed run's time and the system actor).</summary>
    private sealed class HistoryWriter(AdmDbContext db, DateTimeOffset initialAt)
    {
        public void Add(string area, string key, object snapshot) =>
            Put(area, key, 1, snapshot, "Initial configuration", "الإعداد الأوّلي", initialAt, null);

        public void Put(string area, string key, int versionNo, object snapshot, string en, string ar, DateTimeOffset at, UserSummary? by, bool restorable = true) =>
            db.ConfigVersions.Add(new ConfigVersion
            {
                Id = Guid.CreateVersion7(), Area = area, ObjectKey = key, VersionNo = versionNo, Snapshot = JsonSerializer.Serialize(snapshot, ConfigHistory.Json),
                Restorable = restorable, ChangedBy = by?.Id.ToString() ?? SeedActor, ChangedByName = by?.NameEn ?? "System", ChangedAt = at, SummaryEn = en, SummaryAr = ar,
            });
    }
}
