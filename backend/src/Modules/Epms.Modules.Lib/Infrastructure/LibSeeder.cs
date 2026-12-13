using Epms.Kernel.Files;
using System.Text.Json.Nodes;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Application;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Lib.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Epms.Modules.Lib.Infrastructure;

/// <summary>
/// Idempotent demo seed (M03 §11) for "nour": the 30 documents of the mockup, POL-IT-0012's published clauses, generated bilingual
/// clauses for the other published documents, relations and hierarchy, extracted attachment text, the POL-FN-0009 assignment,
/// favourites, recent views and saved views. Other tenants start with an empty library.
/// </summary>
internal static class LibSeeder
{
    // [code, en, ar, category, owner handle, unit, version, status, classification, effective, next review, attestation, frameworks, translation]
    private static readonly (string Code, string En, string Ar, string Cat, string Owner, string Unit, string Ver, string Status, string Cls, string Eff, string Next, bool Attest, string[] Fw, string Tr)[] Docs =
    [
        ("POL-IT-0012", "Acceptable Use Policy", "سياسة الاستخدام المقبول", "sec", "u03", "IT", "3.1", "published", "internal", "2026-10-01", "2027-10-01", true, ["f1", "f3"], "current"),
        ("POL-HR-0003", "Code of Conduct", "مدونة قواعد السلوك", "hr", "u12", "HR", "5.0", "published", "internal", "2026-01-15", "2027-01-15", true, ["f1"], "current"),
        ("POL-IS-0001", "Information Security Policy", "سياسة أمن المعلومات", "sec", "u03", "IT", "4.2", "published", "internal", "2026-03-01", "2027-03-01", true, ["f1", "f3"], "current"),
        ("STD-IS-0004", "Password & Authentication Standard", "معيار كلمات المرور والمصادقة", "sec", "u19", "IT", "2.3", "published", "internal", "2026-06-10", "2028-06-10", true, ["f1", "f3"], "current"),
        ("PRC-IS-0007", "Incident Response Procedure", "إجراء الاستجابة للحوادث", "sec", "u19", "IT", "1.4", "published", "confidential", "2024-11-15", "2026-11-15", true, ["f1"], "outdated"),
        ("POL-PR-0002", "Personal Data Protection Policy", "سياسة حماية البيانات الشخصية", "priv", "u21", "CMP", "2.0", "published", "internal", "2026-05-20", "2027-05-20", true, ["f2"], "current"),
        ("POL-FN-0005", "Travel & Expense Policy", "سياسة السفر والمصروفات", "fin", "u02", "FIN", "3.0", "published", "internal", "2026-02-01", "2027-02-01", true, [], "current"),
        ("POL-LG-0004", "Anti-Bribery & Corruption Policy", "سياسة مكافحة الرشوة والفساد", "leg", "u04", "LEG", "2.1", "published", "public", "2026-04-12", "2027-04-12", true, [], "current"),
        ("POL-HR-0008", "Remote Work Policy", "سياسة العمل عن بُعد", "hr", "u12", "HR", "1.2", "under_revision", "internal", "2025-09-01", "2026-12-28", true, [], "outdated"),
        ("STD-IT-0010", "Cloud Security Standard", "معيار أمن الحوسبة السحابية", "sec", "u19", "IT", "2.0", "in_review", "internal", "", "", false, ["f1"], "missing"),
        ("PRC-FN-0011", "Procurement Approval Procedure", "إجراء اعتماد المشتريات", "prc", "u22", "PRC", "2.2", "published", "internal", "2026-07-01", "2028-07-01", true, ["f3"], "current"),
        ("GDL-IS-0003", "Secure Coding Guideline", "دليل البرمجة الآمنة", "sec", "u19", "IT", "1.1", "published", "internal", "2025-12-01", "2028-12-01", false, ["f1"], "current"),
        ("POL-HS-0001", "Health & Safety Policy", "سياسة الصحة والسلامة", "hs", "u20", "OPS", "3.3", "published", "public", "2026-08-01", "2027-08-01", true, [], "current"),
        ("POL-LG-0006", "Conflict of Interest Policy", "سياسة تعارض المصالح", "leg", "u04", "LEG", "2.0", "published", "internal", "2025-11-01", "2026-11-20", true, [], "current"),
        ("STD-PR-0002", "Data Classification Standard", "معيار تصنيف البيانات", "priv", "u21", "CMP", "1.3", "published", "internal", "2026-09-15", "2028-09-15", true, ["f1", "f2"], "current"),
        ("PRC-IT-0014", "Access Management Procedure", "إجراء إدارة الصلاحيات", "sec", "u03", "IT", "2.0", "approved", "internal", "2026-12-15", "2028-12-15", false, ["f1", "f3"], "current"),
        ("POL-FN-0009", "Delegation of Authority Policy", "سياسة تفويض الصلاحيات", "fin", "u02", "FIN", "4.0", "published", "restricted", "2026-01-01", "2027-01-01", true, [], "current"),
        ("PRC-HR-0012", "Employee Onboarding Procedure", "إجراء تهيئة الموظفين الجدد", "hr", "u12", "HR", "1.5", "published", "internal", "2026-03-10", "2028-03-10", false, [], "current"),
        ("FRM-FN-0002", "Expense Claim Form", "نموذج مطالبة المصروفات", "fin", "u02", "FIN", "1.0", "published", "internal", "2026-02-01", "2029-02-01", false, [], "current"),
        ("POL-IT-0015", "AI Acceptable Use Policy", "سياسة الاستخدام المقبول للذكاء الاصطناعي", "sec", "u03", "IT", "0.3", "draft", "internal", "", "", false, ["f1"], "missing"),
        ("STD-IT-0011", "Backup & Recovery Standard", "معيار النسخ الاحتياطي والاستعادة", "sec", "u19", "IT", "1.0", "in_review", "internal", "", "", false, ["f1", "f3"], "missing"),
        ("POL-OP-0003", "Business Continuity Policy", "سياسة استمرارية الأعمال", "ops", "u28", "RSK", "2.4", "published", "internal", "2025-12-20", "2026-12-20", true, ["f1"], "current"),
        ("PRC-PR-0004", "Data Subject Request Procedure", "إجراء طلبات أصحاب البيانات", "priv", "u21", "CMP", "1.0", "published", "internal", "2026-06-01", "2028-06-01", false, ["f2"], "current"),
        ("POL-HR-0010", "Whistleblowing Policy", "سياسة الإبلاغ عن المخالفات", "leg", "u12", "HR", "2.0", "published", "public", "2026-02-20", "2027-02-20", true, [], "current"),
        ("GDL-HR-0002", "Social Media Guideline", "دليل استخدام وسائل التواصل الاجتماعي", "hr", "u12", "HR", "1.2", "published", "public", "2025-06-01", "2028-06-01", false, [], "current"),
        ("POL-IT-0004", "Clean Desk Policy", "سياسة المكتب النظيف", "sec", "u03", "IT", "2.0", "retired", "internal", "2022-01-01", "", false, [], "current"),
        ("STD-IS-0002", "Encryption Standard", "معيار التشفير", "sec", "u19", "IT", "1.6", "published", "confidential", "2026-04-01", "2028-04-01", true, ["f1", "f3"], "current"),
        ("POL-LG-0001", "Records Retention Policy", "سياسة الاحتفاظ بالسجلات", "leg", "u04", "LEG", "1.0", "archived", "internal", "2019-01-01", "", false, [], "current"),
        // M13 retention demo: archived long ago, past their purge periods (Policy 10 years, Procedure 7 years).
        ("POL-LG-0009", "Paper Records Destruction Policy", "سياسة إتلاف السجلات الورقية", "leg", "u04", "LEG", "1.0", "archived", "internal", "2014-06-01", "", false, [], "current"),
        ("PRC-FN-0003", "Manual Cheque Issuance Procedure", "إجراء إصدار الشيكات اليدوية", "fin", "u02", "FIN", "1.0", "archived", "internal", "2017-03-01", "", false, [], "current"),
        ("PRC-OP-0008", "Vendor Risk Assessment Procedure", "إجراء تقييم مخاطر الموردين", "ops", "u28", "RSK", "0.1", "draft", "internal", "", "", false, ["f1"], "missing"),
        ("POL-RK-0001", "Enterprise Risk Management Policy", "سياسة إدارة المخاطر المؤسسية", "ops", "u28", "RSK", "1.1", "published", "internal", "2026-01-10", "2027-01-10", true, ["f1"], "current"),
    ];

    private static readonly Dictionary<string, string> Emails = new()
    {
        ["u01"] = "sara.alqahtani@nour.example", ["u02"] = "khalid.alotaibi@nour.example", ["u03"] = "noura.alharbi@nour.example",
        ["u04"] = "faisal.alshehri@nour.example", ["u05"] = "reem.aldosari@nour.example", ["u06"] = "omar.alzahrani@nour.example",
        ["u07"] = "lina.haddad@nour.example", ["u12"] = "turki.alanazi@nour.example", ["u19"] = "saad.alqarni@nour.example",
        ["u20"] = "nawaf.albishi@nour.example", ["u21"] = "dana.alomari@nour.example", ["u22"] = "hamad.alyami@nour.example",
        ["u28"] = "sultan.aldossary@nour.example",
    };

    /// <summary>POL-IT-0012 v3.1 as published (the v4.0 proposal with the AI clause is M04/M05 data).</summary>
    private static readonly (string Key, string N, bool H, string En, string Ar)[] AupClauses =
    [
        ("c1", "1", true, "Purpose", "الغرض"),
        ("c1-1", "1.1", false, "This policy sets out the acceptable use of Nour Holding Co. information systems, devices, networks and data, to protect the company, its employees and its customers.", "تحدد هذه السياسة الاستخدام المقبول لأنظمة المعلومات والأجهزة والشبكات والبيانات الخاصة بشركة نور القابضة، لحماية الشركة وموظفيها وعملائها."),
        ("c2", "2", true, "Scope", "النطاق"),
        ("c2-1", "2.1", false, "This policy applies to all employees, contractors, vendors and any other person granted access to company systems, whether on company premises or working remotely.", "تنطبق هذه السياسة على جميع الموظفين والمتعاقدين والموردين وأي شخص آخر يُمنح صلاحية الوصول إلى أنظمة الشركة، سواء داخل مقار الشركة أو أثناء العمل عن بُعد."),
        ("c3", "3", true, "Policy statements", "بنود السياسة"),
        ("c3-1", "3.1", false, "Company systems are provided for business purposes. Limited personal use is permitted if it does not interfere with work, consume excessive resources or breach any other policy.", "توفر أنظمة الشركة لأغراض العمل. يُسمح بالاستخدام الشخصي المحدود بشرط ألا يتعارض مع العمل أو يستهلك موارد مفرطة أو يخالف أي سياسة أخرى."),
        ("c3-2", "3.2", false, "Users must protect their credentials, must not share passwords, and must use multi-factor authentication wherever it is available.", "يجب على المستخدمين حماية بيانات الدخول الخاصة بهم، وعدم مشاركة كلمات المرور، واستخدام المصادقة متعددة العوامل حيثما كانت متاحة."),
        ("c3-3", "3.3", false, "Confidential and Restricted information must not be stored on personal devices or personal cloud accounts, or sent to personal email addresses.", "يُمنع تخزين المعلومات السرية والمقيدة على الأجهزة الشخصية أو حسابات التخزين السحابي الشخصية، أو إرسالها إلى عناوين البريد الإلكتروني الشخصية."),
        ("c3-4", "3.4", false, "Users must not install unapproved software or browser extensions on company devices.", "يُمنع تثبيت البرمجيات أو إضافات المتصفح غير المعتمدة على أجهزة الشركة."),
        ("c3-6", "3.5", false, "Lost or stolen devices must be reported to the IT Service Desk within 2 hours.", "يجب الإبلاغ عن الأجهزة المفقودة أو المسروقة لمكتب خدمة التقنية خلال ساعتين."),
        ("c4", "4", true, "Monitoring", "المراقبة"),
        ("c4-1", "4.1", false, "The company may monitor the use of its systems in line with applicable law to ensure security and compliance with this policy.", "يجوز للشركة مراقبة استخدام أنظمتها وفقاً للأنظمة المعمول بها لضمان الأمن والالتزام بهذه السياسة."),
        ("c5", "5", true, "Compliance and exceptions", "الالتزام والاستثناءات"),
        ("c5-1", "5.1", false, "Violations may lead to disciplinary action. Exceptions must be requested through EPMS and approved before use; they are time-bound and may not exceed 12 months.", "قد تؤدي المخالفات إلى إجراءات تأديبية. يجب طلب الاستثناءات عبر النظام واعتمادها قبل الاستخدام، وتكون محددة المدة ولا تتجاوز 12 شهراً."),
    ];

    private static readonly (string From, string To, string Kind)[] Relations =
    [
        ("POL-IT-0012", "POL-IS-0001", RelationKinds.Implements),
        ("POL-IT-0012", "STD-IS-0004", RelationKinds.Supports),
        ("POL-IT-0012", "STD-PR-0002", RelationKinds.References),
        ("POL-IT-0012", "POL-IT-0004", RelationKinds.Supersedes),
        ("POL-PR-0002", "STD-PR-0002", RelationKinds.References),
        ("PRC-PR-0004", "POL-PR-0002", RelationKinds.Implements),
        ("FRM-FN-0002", "POL-FN-0005", RelationKinds.Supports),
        ("POL-FN-0005", "POL-FN-0009", RelationKinds.References),
        ("STD-IS-0002", "STD-PR-0002", RelationKinds.References),
        ("POL-OP-0003", "POL-RK-0001", RelationKinds.References),
    ];

    private static readonly (string Child, string Parent)[] Hierarchy =
    [
        ("STD-IS-0004", "POL-IS-0001"), ("STD-IS-0002", "POL-IS-0001"), ("PRC-IS-0007", "POL-IS-0001"),
        ("PRC-IT-0014", "STD-IS-0004"), ("PRC-FN-0011", "POL-FN-0009"), ("PRC-PR-0004", "POL-PR-0002"), ("STD-PR-0002", "POL-PR-0002"),
    ];

    private static readonly (string Code, string Name, string Text)[] Attachments =
    [
        ("POL-FN-0005", "Per diem rates 2026.pdf", "Per diem rates for business travel. Riyadh, Jeddah and Dammam: 600 SAR per night. Other cities: 450 SAR. International travel follows the Finance schedule. بدل السفر اليومي للرياض وجدة والدمام 600 ريال لليلة."),
        ("POL-IT-0012", "Acceptable use quick guide.pdf", "Acceptable use quick guide: use company systems for work, never share passwords, use MFA, keep confidential data off personal devices and report a lost device within 2 hours. الدليل السريع للاستخدام المقبول."),
        ("POL-IT-0012", "Approved software list.xlsx", "Approved software list: Microsoft 365, Zoom, Adobe Acrobat Reader, 7-Zip, Google Chrome. Browser extensions need IT approval. قائمة البرمجيات المعتمدة."),
        ("PRC-IS-0007", "Incident severity matrix.pdf", "Incident severity matrix: critical incidents are escalated to the CISO within 30 minutes; ransomware, data breach and outage scenarios. مصفوفة شدة الحوادث."),
    ];

    public static async Task SeedAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        if (tenant.Slug != "nour") return;
        var db = sp.GetRequiredService<LibDbContext>();
        if (await db.Documents.AnyAsync(ct)) return;
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var users = sp.GetRequiredService<IUserDirectory>();
        var taxonomy = sp.GetRequiredService<ITaxonomy>();
        var types = sp.GetRequiredService<IDocumentTypeCatalogue>();
        var org = sp.GetRequiredService<IOrgDirectory>();
        var audit = sp.GetRequiredService<IAuditWriter>();
        var calendar = sp.GetRequiredService<ICalendar>();
        var now = sp.GetRequiredService<IClock>().UtcNow;

        var people = new Dictionary<string, Guid>();
        foreach (var (handle, email) in Emails)
            if ((await users.FindAsync(email, 5, ct)).FirstOrDefault(u => u.Email.Equals(email, StringComparison.OrdinalIgnoreCase)) is { } u) people[handle] = u.Id;
        if (!people.ContainsKey("u03")) return; // the identity seed hasn't run (tests that build their own tenants)
        var cats = (await taxonomy.CategoriesAsync(ct)).ToDictionary(c => c.Key, c => c.Id);
        var typeInfo = (await types.ListAsync(true, ct)).ToDictionary(t => t.Code);
        var financeApprovers = (await org.GroupsAsync(ct)).FirstOrDefault(g => g.NameEn == "Finance approvers")?.Id;
        var today = calendar.Today;

        // Attachments are stored as real (clean) files so the reader can download them; the seed keeps their text as plain text.
        var files = sp.GetRequiredService<IFileService>();
        var attachmentFiles = new Dictionary<string, Guid>();
        foreach (var (code, name, text) in Attachments)
            attachmentFiles[name] = await files.StoreGeneratedAsync("lib", code, Path.ChangeExtension(name, ".txt"), "text/plain", System.Text.Encoding.UTF8.GetBytes(text), ct);

        await uow.ExecuteAsync(async c =>
        {
            var byCode = new Dictionary<string, Document>();
            var i = 0;
            foreach (var r in Docs)
            {
                var type = r.Code[..3];
                var t = typeInfo.GetValueOrDefault(type);
                var approved = r.Status is not (DocumentStatuses.Draft or DocumentStatuses.InReview);
                var custom = new JsonObject();
                if (type is "POL" or "STD" && r.Status != DocumentStatuses.Draft) custom["regulatory_reference"] = RegRef(r.Code);
                // Required risk rating (POL/STD/PRC) on everything past draft; drafts keep the "required details missing" flag.
                if (type is "POL" or "STD" or "PRC" && r.Status != DocumentStatuses.Draft)
                    custom["risk_rating"] = r.Cls switch { "restricted" => "critical", "confidential" => "high", "public" => "low", _ => "medium" };
                var d = new Document
                {
                    Id = Guid.CreateVersion7(), Code = r.Code, TypeCode = type, TitleEn = r.En, TitleAr = r.Ar,
                    SummaryEn = $"Defines the rules and responsibilities for {Topic(r.En).ToLowerInvariant()} across Nour Holding Co.",
                    SummaryAr = $"تحدد القواعد والمسؤوليات الخاصة بـ{TopicAr(r.Ar)} في شركة نور القابضة.",
                    CategoryId = cats.GetValueOrDefault(r.Cat), OwnerId = people.GetValueOrDefault(r.Owner, people["u03"]), DepartmentCode = r.Unit,
                    Classification = r.Cls, MasterLanguage = "en", Languages = ["en", "ar"], Status = r.Status,
                    ReviewFrequencyMonths = t?.ReviewMonths ?? 12, EffectiveDate = Date(r.Eff), NextReviewDate = Date(r.Next), AttestationRequired = r.Attest,
                    CurrentVersionLabel = r.Ver, TranslationStatus = r.Tr, Custom = custom.ToJsonString(), FrameworkIds = [.. r.Fw],
                    Tags = Tags(r.Cat), EverApproved = approved, CreatedBy = people.GetValueOrDefault(r.Owner),
                    CreatedAt = now.AddDays(-400 + i * 7), UpdatedAt = now.AddDays(-30 + i), Version = 1,
                };
                byCode[r.Code] = d;
                db.Documents.Add(d);
                db.ViewStats.Add(new DocumentViewStat { DocumentId = d.Id, Day = today.AddDays(-1), Views = 120 + r.Code[5] * 37 % 2400 });
                i++;
            }

            foreach (var (child, parent) in Hierarchy)
                if (byCode.TryGetValue(child, out var ch) && byCode.TryGetValue(parent, out var pa)
                    && typeInfo.TryGetValue(ch.TypeCode, out var ti) && ti.ParentTypeCodes.Contains(pa.TypeCode))
                    ch.ParentDocumentId = pa.Id;

            foreach (var (from, to, kind) in Relations)
                db.Relations.Add(new DocumentRelation { Id = Guid.CreateVersion7(), FromId = byCode[from].Id, ToId = byCode[to].Id, Kind = kind, CreatedAt = now });

            // POL-FN-0009 (Restricted): the Finance approvers group plus Khalid (owner), Reem (policy admin) and Lina (auditor). BR-11.
            var dofa = byCode["POL-FN-0009"];
            var assignedUsers = new[] { "u02", "u05", "u07" }.Where(people.ContainsKey).Select(h => people[h]).ToList();
            await Assignments.ReplaceAsync(db, dofa, assignedUsers, financeApprovers is { } g ? [g] : [], null, now, c);

            // Clauses: POL-IT-0012 from the mockup; 4–6 generated bilingual clauses for the other published documents.
            var sort = 0;
            foreach (var cl in AupClauses)
                db.SeedClauses.Add(new SeedClause { DocumentId = byCode["POL-IT-0012"].Id, StableKey = cl.Key, Number = cl.N, Heading = cl.H, TextEn = cl.En, TextAr = cl.Ar, Sort = sort++ });
            foreach (var r in Docs.Where(r => r.Code != "POL-IT-0012" && r.Status is "published" or "under_revision" or "retired"))
            {
                var d = byCode[r.Code];
                sort = 0;
                foreach (var cl in Generated(r.En, r.Ar, d.ReviewFrequencyMonths ?? 12, r.Code))
                    db.SeedClauses.Add(new SeedClause { DocumentId = d.Id, StableKey = cl.Key, Number = cl.N, Heading = cl.H, TextEn = cl.En, TextAr = cl.Ar, Sort = sort++ });
            }
            foreach (var (code, name, text) in Attachments)
                db.AttachmentTexts.Add(new AttachmentText { DocumentId = byCode[code].Id, FileId = attachmentFiles[name], Name = name, Text = text, ExtractedAt = now });

            // Personal shortcuts for the employee persona (Sara) and the policy admin (Reem).
            if (people.TryGetValue("u01", out var sara))
            {
                foreach (var code in new[] { "POL-IT-0012", "POL-HR-0003", "POL-FN-0005" })
                    db.Favourites.Add(new Favourite { UserId = sara, DocumentId = byCode[code].Id, CreatedAt = now.AddDays(-20) });
                var m = 0;
                foreach (var code in new[] { "POL-IT-0012", "POL-HR-0008", "POL-FN-0005", "POL-PR-0002" })
                    db.RecentViews.Add(new RecentView { UserId = sara, DocumentId = byCode[code].Id, ViewedAt = now.AddHours(-3 - 20 * m++) });
                db.SavedViews.Add(new SavedView
                {
                    Id = Guid.CreateVersion7(), UserId = sara, Screen = "library", Name = "Security policies",
                    Query = new JsonObject { ["category"] = cats.GetValueOrDefault("sec").ToString(), ["scope"] = "all" }.ToJsonString(), CreatedAt = now,
                });
            }
            if (people.TryGetValue("u05", out var reem))
                db.SavedViews.Add(new SavedView
                {
                    Id = Guid.CreateVersion7(), UserId = reem, Screen = "documents", Name = "Overdue reviews",
                    Query = new JsonObject { ["overdue"] = "true" }.ToJsonString(), CreatedAt = now,
                });
            // Shortcut views for each persona (§11): "Mine" (library, applicable to me), "This month" (effective / due this month), "Overdue".
            var monthStart = new DateOnly(today.Year, today.Month, 1);
            var monthEnd = monthStart.AddMonths(1).AddDays(-1);
            foreach (var (handle, workspace) in new[] { ("u01", false), ("u03", true), ("u05", true), ("u06", true) })
            {
                if (!people.TryGetValue(handle, out var uid)) continue;
                void View(string screen, string name, JsonObject q) =>
                    db.SavedViews.Add(new SavedView { Id = Guid.CreateVersion7(), UserId = uid, Screen = screen, Name = name, Query = q.ToJsonString(), CreatedAt = now });
                View("library", "Mine", new JsonObject { ["scope"] = "mine" });
                if (workspace)
                {
                    View("documents", "Overdue", new JsonObject { ["overdue"] = "true" });
                    View("documents", "This month", new JsonObject { ["reviewFrom"] = monthStart.ToString("yyyy-MM-dd"), ["reviewTo"] = monthEnd.ToString("yyyy-MM-dd") });
                }
                else View("library", "This month", new JsonObject { ["scope"] = "all", ["effectiveFrom"] = monthStart.ToString("yyyy-MM-dd"), ["effectiveTo"] = monthEnd.ToString("yyyy-MM-dd") });
            }
            audit.Record("lib.demo.seeded", "lib.document", tenant.Slug, after: new { documents = Docs.Length });
        }, ct);

        // The search index is rebuilt from the database; a search outage must not fail the seed.
        try { await sp.GetRequiredService<LibIndexer>().RebuildAsync(ct); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("Lib.Seed").LogWarning(e, "Library index rebuild after seeding failed");
        }
    }

    private static DateOnly? Date(string s) => string.IsNullOrEmpty(s) ? null : DateOnly.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

    private static string Topic(string en) => System.Text.RegularExpressions.Regex.Replace(en, " (Policy|Standard|Procedure|Guideline|Form)$", "");
    private static string TopicAr(string ar) => System.Text.RegularExpressions.Regex.Replace(ar, "^(سياسة|معيار|إجراء|دليل|نموذج)\\s", "");

    private static string RegRef(string code) => code[4..6] switch
    {
        "IS" or "IT" => "NCA ECC-1:2018 · 2-1",
        "PR" => "PDPL Art. 19",
        "FN" => "SAMA CSF 3.1",
        "HR" => "Labor Law Art. 12",
        "LG" => "Anti-Bribery Law Art. 1",
        _ => "ISO 22301 · 5.2",
    };

    private static List<string> Tags(string cat) => cat switch
    {
        "sec" => ["security", "it"],
        "hr" => ["people"],
        "fin" => ["finance", "expenses"],
        "priv" => ["privacy", "pdpl"],
        "leg" => ["ethics"],
        "ops" => ["risk"],
        _ => [],
    };

    internal static IEnumerable<(string Key, string N, bool H, string En, string Ar)> Generated(string titleEn, string titleAr, int months, string code)
    {
        var topic = Topic(titleEn).ToLowerInvariant();
        var topicAr = TopicAr(titleAr);
        yield return ("c1", "1", true, "Purpose", "الغرض");
        yield return ("c1-1", "1.1", false, $"This document defines the requirements for {topic} across Nour Holding Co. and its subsidiaries.",
            $"تحدد هذه الوثيقة متطلبات {topicAr} في شركة نور القابضة وشركاتها التابعة.");
        yield return ("c2", "2", true, "Requirements", "المتطلبات");
        yield return ("c2-1", "2.1", false, $"All employees and contractors must follow the {titleEn} and complete the related awareness training within 30 days of joining.",
            $"يجب على جميع الموظفين والمتعاقدين الالتزام بـ{titleAr} وإكمال التدريب التوعوي المرتبط بها خلال 30 يومًا من الالتحاق.");
        yield return ("c2-2", "2.2", false, $"Department heads apply the {topic} requirements in their units and report exceptions to Compliance.",
            $"يطبّق رؤساء الإدارات متطلبات {topicAr} في وحداتهم ويبلغون الالتزام بأي استثناءات.");
        if (code[5] % 2 == 0)
            yield return ("c2-3", "2.3", false, "Records that show compliance with this document are kept for the retention period of its document type.",
                "تُحفظ السجلات التي تثبت الالتزام بهذه الوثيقة طوال مدة الاحتفاظ المحددة لنوعها.");
        yield return ("c3", "3", true, "Review", "المراجعة");
        yield return ("c3-1", "3.1", false, $"The owner reviews this document at least every {months} months, or sooner after a significant change.",
            $"يراجع المالك هذه الوثيقة مرة كل {months} شهرًا على الأقل، أو قبل ذلك عند حدوث تغيير جوهري.");
    }
}
