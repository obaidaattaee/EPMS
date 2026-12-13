using System.Text;
using System.Text.Json.Nodes;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Files;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Authoring.Application;
using Epms.Modules.Authoring.Domain;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Epms.Modules.Authoring.Infrastructure;

/// <summary>
/// Idempotent demo seed (M04 §11). Every tenant gets the default templates (POL/STD/PRC/GDL/FRM) and settings. "nour" also gets the
/// POL-IT-0012 v4.0 draft (changed 3.2 and 3.6, the AI-suggested clause 3.5, Saad as co-author, two comment threads and two clean
/// attachments) and template drafts for POL-IT-0015 and PRC-OP-0008. POL-IT-0012 stays Published until "New version" is pressed (D-M04-3).
/// </summary>
internal static class AutSeeder
{
    private sealed record Sec(string Key, string En, string Ar, bool Mandatory, string GEn, string GAr);

    private static readonly Sec Purpose = new("purpose", "Purpose", "الغرض", true, "Explain in 2–3 sentences why this document exists.", "اشرح في جملتين أو ثلاث سبب وجود هذه الوثيقة.");
    private static readonly Sec Scope = new("scope", "Scope", "النطاق", true, "Who and what it applies to, including contractors and systems.", "على من وعلى ماذا تنطبق، بما في ذلك المتعاقدين والأنظمة.");
    private static readonly Sec Roles = new("roles", "Roles and responsibilities", "الأدوار والمسؤوليات", true, "List each role and what it is accountable for.", "اذكر كل دور وما يُساءل عنه.");
    private static readonly Sec Statements = new("statements", "Policy statements", "بنود السياسة", true, "Numbered, testable \"must / must not\" statements. One requirement per clause.", "بنود مرقمة قابلة للتحقق بصيغة \"يجب / لا يجوز\". متطلب واحد لكل بند.");
    private static readonly Sec Compliance = new("compliance_monitoring", "Compliance and monitoring", "الامتثال والمتابعة", true, "How compliance is measured and what happens on breach.", "كيف يُقاس الامتثال وما يترتب على المخالفة.");
    private static readonly Sec Exceptions = new("exceptions", "Exceptions", "الاستثناءات", true, "Refer to the exception process; maximum 12 months.", "أشر إلى إجراء الاستثناءات؛ بحد أقصى 12 شهراً.");
    private static readonly Sec Related = new("related", "Related documents", "الوثائق ذات العلاقة", false, "Link standards and procedures that implement this policy.", "اربط المعايير والإجراءات المنفِّذة لهذه السياسة.");
    private static readonly Sec History = new("history", "Revision history", "سجل المراجعات", true, "Filled automatically from version history.", "يُعبأ تلقائياً من سجل الإصدارات.");

    private static readonly (string Type, string En, string Ar, Sec[] Sections)[] Templates =
    [
        ("POL", "Policy — standard", "سياسة — قياسي", [Purpose, Scope, Roles, Statements, Compliance, Exceptions, Related, History]),
        ("STD", "Technical standard", "معيار تقني", [Purpose, Scope, Roles, Statements with { Key = "requirements", En = "Requirements", Ar = "المتطلبات" }, Compliance, Related, History]),
        ("PRC", "Procedure", "إجراء", [Purpose, Scope, new("steps", "Procedure steps", "خطوات الإجراء", true, "Numbered steps with the responsible role for each.", "خطوات مرقمة مع الدور المسؤول عن كل خطوة."), Related, History]),
        ("GDL", "Guideline", "إرشاد", [Purpose, Scope, new("advice", "Recommended practice", "الممارسة الموصى بها", true, "Advice, not mandatory requirements.", "توصيات وليست متطلبات إلزامية."), History]),
        ("FRM", "Form", "نموذج", [Purpose, new("fields", "Form fields", "حقول النموذج", true, "List each field, whether it is required and who fills it in.", "اذكر كل حقل وهل هو إلزامي ومن يعبئه."), new("instructions", "Instructions", "التعليمات", false, "How to complete and submit the form.", "طريقة تعبئة النموذج وإرساله.")]),
    ];

    /// <summary>POL-IT-0012 v4.0: the published v3.1 clauses with the proposed changes (mockup data).</summary>
    private static readonly (string SecKey, string SecStable, string En, string Ar, bool Mandatory, (string Key, string En, string Ar, bool Ai)[] Clauses)[] Aup =
    [
        ("purpose", "c1", "Purpose", "الغرض", true, [("c1-1", "This policy sets out the acceptable use of Nour Holding Co. information systems, devices, networks and data, to protect the company, its employees and its customers.", "تحدد هذه السياسة الاستخدام المقبول لأنظمة المعلومات والأجهزة والشبكات والبيانات الخاصة بشركة نور القابضة، لحماية الشركة وموظفيها وعملائها.", false)]),
        ("scope", "c2", "Scope", "النطاق", true, [("c2-1", "This policy applies to all employees, contractors, vendors and any other person granted access to company systems, whether on company premises or working remotely.", "تنطبق هذه السياسة على جميع الموظفين والمتعاقدين والموردين وأي شخص آخر يُمنح صلاحية الوصول إلى أنظمة الشركة، سواء داخل مقار الشركة أو أثناء العمل عن بُعد.", false)]),
        ("statements", "c3", "Policy statements", "بنود السياسة", true,
        [
            ("c3-1", "Company systems are provided for business purposes. Limited personal use is permitted if it does not interfere with work, consume excessive resources or breach any other policy.", "توفر أنظمة الشركة لأغراض العمل. يُسمح بالاستخدام الشخصي المحدود بشرط ألا يتعارض مع العمل أو يستهلك موارد مفرطة أو يخالف أي سياسة أخرى.", false),
            ("c3-2", "Users must protect their credentials, must not share passwords, and must use multi-factor authentication on all company systems and remote access.", "يجب على المستخدمين حماية بيانات الدخول الخاصة بهم، وعدم مشاركة كلمات المرور، واستخدام المصادقة متعددة العوامل في جميع أنظمة الشركة والوصول عن بُعد.", false),
            ("c3-3", "Confidential and Restricted information must not be stored on personal devices or personal cloud accounts, or sent to personal email addresses.", "يُمنع تخزين المعلومات السرية والمقيدة على الأجهزة الشخصية أو حسابات التخزين السحابي الشخصية، أو إرسالها إلى عناوين البريد الإلكتروني الشخصية.", false),
            ("c3-4", "Users must not install unapproved software or browser extensions on company devices.", "يُمنع تثبيت البرمجيات أو إضافات المتصفح غير المعتمدة على أجهزة الشركة.", false),
            ("c3-5", "Only approved generative AI tools may be used for company work, and Confidential or Restricted information must never be entered into public AI services.", "لا يجوز استخدام أدوات الذكاء الاصطناعي التوليدي في أعمال الشركة إلا المعتمدة منها، ويُمنع منعاً باتاً إدخال المعلومات السرية أو المقيدة في خدمات الذكاء الاصطناعي العامة.", true),
            ("c3-6", "Lost or stolen devices must be reported to the IT Service Desk within 1 hour.", "يجب الإبلاغ عن الأجهزة المفقودة أو المسروقة لمكتب خدمة التقنية خلال ساعة واحدة.", false),
        ]),
        ("monitoring", "c4", "Monitoring", "المراقبة", false, [("c4-1", "The company may monitor the use of its systems in line with applicable law to ensure security and compliance with this policy.", "يجوز للشركة مراقبة استخدام أنظمتها وفقاً للأنظمة المعمول بها لضمان الأمن والالتزام بهذه السياسة.", false)]),
        ("compliance_exceptions", "c5", "Compliance and exceptions", "الالتزام والاستثناءات", false, [("c5-1", "Violations may lead to disciplinary action. Exceptions must be requested through EPMS and approved before use; they are time-bound and may not exceed 12 months.", "قد تؤدي المخالفات إلى إجراءات تأديبية. يجب طلب الاستثناءات عبر النظام واعتمادها قبل الاستخدام، وتكون محددة المدة ولا تتجاوز 12 شهراً.", false)]),
    ];

    private const string C32Old = "Users must protect their credentials, must not share passwords, and must use multi-factor authentication wherever it is available.";
    private const string C32OldAr = "يجب على المستخدمين حماية بيانات الدخول الخاصة بهم، وعدم مشاركة كلمات المرور، واستخدام المصادقة متعددة العوامل حيثما كانت متاحة.";

    /// <summary>
    /// POL-IT-0012's clauses as they read in an earlier version (M05 §11): 3.1 is the published text (mock <c>en</c>/<c>ar</c>), 3.0 had a
    /// shorter personal-use clause, 2.0 predates the classification wording, and 1.0 had neither remote work nor device rules.
    /// </summary>
    private static (string SecKey, string SecStable, string En, string Ar, bool Mandatory, (string Key, string En, string Ar, bool Ai)[] Clauses)[] AupAt(string version)
    {
        var overrides = new Dictionary<string, (string En, string Ar)?>
        {
            ["c3-5"] = null,
            ["c3-2"] = (C32Old, C32OldAr),
            ["c3-6"] = ("Lost or stolen devices must be reported to the IT Service Desk within 2 hours.", "يجب الإبلاغ عن الأجهزة المفقودة أو المسروقة لمكتب خدمة التقنية خلال ساعتين."),
        };
        if (version is "3.0" or "2.0" or "1.0")
            overrides["c3-1"] = ("Company systems are provided for business purposes. Limited personal use is permitted.", "توفر أنظمة الشركة لأغراض العمل. يُسمح بالاستخدام الشخصي المحدود.");
        if (version is "2.0")
            overrides["c3-3"] = ("Company information must not be stored on personal devices or personal cloud accounts.", "يُمنع تخزين معلومات الشركة على الأجهزة الشخصية أو حسابات التخزين السحابي الشخصية.");
        if (version is "2.0" or "1.0")
            overrides["c3-6"] = ("Lost or stolen devices must be reported to the IT Service Desk within 24 hours.", "يجب الإبلاغ عن الأجهزة المفقودة أو المسروقة لمكتب خدمة التقنية خلال 24 ساعة.");
        if (version is "1.0")
        {
            overrides["c2-1"] = ("This policy applies to all employees, contractors and vendors granted access to company systems.", "تنطبق هذه السياسة على جميع الموظفين والمتعاقدين والموردين الذين يُمنحون صلاحية الوصول إلى أنظمة الشركة.");
            overrides["c3-3"] = null;
            overrides["c3-6"] = null;
        }
        return [.. Aup.Select(s => s with
        {
            Clauses = [.. s.Clauses.Where(c => !overrides.TryGetValue(c.Key, out var o) || o is not null)
                .Select(c => overrides.TryGetValue(c.Key, out var o) && o is { } t ? (c.Key, t.En, t.Ar, false) : c)],
        })];
    }

    /// <summary>The POL-IT-0012 history from mock.js <c>versions</c>.</summary>
    private static readonly (string V, string Cls, string Date, string Author, string Status, string En, string Ar)[] AupHistory =
    [
        ("1.0", "major", "2023-04-01", "u03", "archived", "Initial version.", "الإصدار الأول."),
        ("2.0", "major", "2024-09-15", "u03", "superseded", "Added remote-work and personal device rules.", "إضافة قواعد العمل عن بعد والأجهزة الشخصية."),
        ("3.0", "major", "2025-10-01", "u19", "superseded", "Aligned with the new data classification standard.", "المواءمة مع معيار تصنيف البيانات الجديد."),
        ("3.1", "minor", "2026-10-01", "u03", "published", "Clarified limited personal use; editorial fixes.", "توضيح الاستخدام الشخصي المحدود وتصحيحات تحريرية."),
    ];

    /// <summary>Every seeded library document other than POL-IT-0012 gets one version in its current state (M05 §11).</summary>
    private static readonly string[] LibraryCodes =
    [
        "POL-HR-0003", "POL-IS-0001", "STD-IS-0004", "PRC-IS-0007", "POL-PR-0002", "POL-FN-0005", "POL-LG-0004", "POL-HR-0008", "STD-IT-0010",
        "PRC-FN-0011", "GDL-IS-0003", "POL-HS-0001", "POL-LG-0006", "STD-PR-0002", "PRC-IT-0014", "POL-FN-0009", "PRC-HR-0012", "FRM-FN-0002",
        "STD-IT-0011", "POL-OP-0003", "PRC-PR-0004", "POL-HR-0010", "GDL-HR-0002", "POL-IT-0004", "STD-IS-0002", "POL-LG-0001", "POL-RK-0001", "POL-LG-0009", "PRC-FN-0003",
    ];

    private static readonly Dictionary<string, string> Emails = new()
    {
        ["u03"] = "noura.alharbi@nour.example", ["u06"] = "omar.alzahrani@nour.example", ["u19"] = "saad.alqarni@nour.example",
        ["u28"] = "sultan.aldossary@nour.example",
    };

    public static async Task SeedAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        var db = sp.GetRequiredService<AutDbContext>();
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var now = sp.GetRequiredService<IClock>().UtcNow;
        if (!await db.Templates.AnyAsync(ct))
        {
            await uow.ExecuteAsync(_ =>
            {
                foreach (var (type, en, ar, sections) in Templates)
                {
                    var t = new Template { Id = Guid.CreateVersion7(), TypeCode = type, NameEn = en, NameAr = ar, UpdatedAt = now };
                    db.Templates.Add(t);
                    var i = 0;
                    foreach (var s in sections)
                        db.TemplateSections.Add(new TemplateSection
                        {
                            TemplateId = t.Id, Key = s.Key, TitleEn = s.En, TitleAr = s.Ar, GuidanceEn = s.GEn, GuidanceAr = s.GAr, Mandatory = s.Mandatory, Sort = i++,
                        });
                }
                if (!db.Settings.Local.Any()) db.Settings.Add(new AutSettings());
                return Task.CompletedTask;
            }, ct);
        }
        if (tenant.Slug != "nour" || await db.Variants.AnyAsync(ct)) return;

        var users = sp.GetRequiredService<IUserDirectory>();
        var people = new Dictionary<string, Guid>();
        foreach (var (handle, email) in Emails)
            if ((await users.FindAsync(email, 5, ct)).FirstOrDefault(u => u.Email.Equals(email, StringComparison.OrdinalIgnoreCase)) is { } u) people[handle] = u.Id;
        var docs = sp.GetRequiredService<IDocumentCatalogue>();
        var aup = await docs.GetByCodeAsync("POL-IT-0012", ct);
        if (aup is null || !people.ContainsKey("u03")) return; // the library or identity seed hasn't run
        var versions = sp.GetRequiredService<IVersionCommands>();
        var files = sp.GetRequiredService<IFileService>();
        var audit = sp.GetRequiredService<IAuditWriter>();
        var templates = sp.GetRequiredService<TemplateService>();
        var noura = people["u03"];

        var seeding = sp.GetRequiredService<IVersionSeeding>();
        var lifecycle = sp.GetRequiredService<IDocumentLifecycle>();

        // POL-IT-0012 history (M05 §11): each version is written while it is a draft, then walked to its status (the guards still apply).
        var history = new List<(string Status, Guid Id)>();
        foreach (var h in AupHistory)
        {
            var author = people.GetValueOrDefault(h.Author, noura);
            var at = new DateTimeOffset(DateOnly.Parse(h.Date, System.Globalization.CultureInfo.InvariantCulture).ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero);
            var draft = await versions.CreateDraftAsync(aup.Id, author, null, null, ct);
            await uow.ExecuteAsync(async c =>
            {
                foreach (var lang in new[] { "en", "ar" })
                    await AddVariantAsync(db, aup.Id, draft.Id, lang, lang == aup.MasterLanguage, AupContent(lang, new Dictionary<string, Guid>(), AupAt(h.V)), author, at.AddDays(-7), c);
            }, ct);
            var frozen = await seeding.FreezeAsync(draft.Id, new SeedVersionSpec(h.V, h.Cls, "published", at, h.En, h.Ar), ct);
            history.Add((h.Status, frozen.Id));
        }
        foreach (var (status, id) in history.Where(x => x.Status == "archived"))
            await seeding.MoveAsync(id, "archived", now.AddDays(-30), ct);
        var published = history.Last(x => x.Status == "published").Id;
        await lifecycle.SetVersionAsync(aup.Id, "3.1", published, ct);

        // POL-IT-0012 v4.0 (master English + Arabic), Saad as co-author; written as a draft, then submitted for review below.
        // POL-IT-0012 v4.0 draft (master English + Arabic), Saad as co-author.
        var v4 = await versions.CreateDraftAsync(aup.Id, noura, aup.CurrentVersionLabel, null, ct);
        if (people.TryGetValue("u19", out var saad)) await versions.SetCoAuthorsAsync(v4.Id, [saad], ct);
        var threadAi = Guid.CreateVersion7();
        var threadLost = Guid.CreateVersion7();
        var marks = new Dictionary<string, Guid> { ["c3-5"] = threadAi, ["c3-6"] = threadLost };
        var attachments = new List<Guid>
        {
            await files.StoreGeneratedAsync("aut", aup.Code, "Approved software list.txt", "text/plain",
                Encoding.UTF8.GetBytes("Approved software list: Microsoft 365, Zoom, Adobe Acrobat Reader, 7-Zip, Google Chrome. Browser extensions need IT approval."), ct),
            await files.StoreGeneratedAsync("aut", aup.Code, "Acceptable use quick guide.txt", "text/plain",
                Encoding.UTF8.GetBytes("Acceptable use quick guide: use company systems for work, never share passwords, use MFA and report a lost device within 1 hour."), ct),
        };
        var drafts = new List<(string Code, Guid VersionId)>();
        foreach (var (code, owner, label) in new[] { ("POL-IT-0015", "u03", "0.2"), ("PRC-OP-0008", "u28", (string?)null) })
        {
            var d = await docs.GetByCodeAsync(code, ct);
            if (d is null || d.Status != DocumentStatuses.Draft) continue;
            var v = await versions.CreateDraftAsync(d.Id, people.GetValueOrDefault(owner, noura), label, null, ct);
            drafts.Add((code, v.Id));
        }

        await uow.ExecuteAsync(async c =>
        {
            foreach (var lang in new[] { "en", "ar" })
            {
                var content = AupContent(lang, marks, lang == "ar" ? AupV4Arabic() : null);
                var variant = new ContentVariant
                {
                    Id = Guid.CreateVersion7(), DocumentId = aup.Id, VersionId = v4.Id, Language = lang, IsMaster = lang == aup.MasterLanguage,
                    ContentJson = content.ToJsonString(), ContentHash = Projection.Hash(content), SavedAt = now.AddDays(-2), SavedBy = noura,
                };
                db.Variants.Add(variant);
                if (lang == "en")
                {
                    // Threads are anchored to the master variant (comment marks in the content); Projection re-anchors them on save.
                    db.Threads.Add(new CommentThread { Id = threadAi, VariantId = variant.Id, ClauseKey = "c3-5", Quote = "generative AI tools", CreatedBy = people.GetValueOrDefault("u06", noura), CreatedAt = now.AddDays(-2) });
                    db.Comments.Add(new Comment { Id = Guid.CreateVersion7(), ThreadId = threadAi, AuthorId = people.GetValueOrDefault("u06", noura), Body = "Should 3.5 also cover AI browser extensions?", CreatedAt = now.AddDays(-2) });
                    db.Comments.Add(new Comment { Id = Guid.CreateVersion7(), ThreadId = threadAi, AuthorId = noura, Body = "Will add in v4.1.", CreatedAt = now.AddDays(-2).AddHours(1) });
                    db.Threads.Add(new CommentThread { Id = threadLost, VariantId = variant.Id, ClauseKey = "c3-6", Quote = "within 1 hour", CreatedBy = people.GetValueOrDefault("u19", noura), CreatedAt = now.AddHours(-5) });
                    db.Comments.Add(new Comment { Id = Guid.CreateVersion7(), ThreadId = threadLost, AuthorId = people.GetValueOrDefault("u19", noura), Body = $"@{{{noura}}} 1 hour aligns with PRC-IS-0007 ✔", CreatedAt = now.AddHours(-5) });
                }
                await Projection.ApplyAsync(db, variant, content, c);
            }
            var sort = 0;
            foreach (var (fileId, kind, en, ar) in new[] { (attachments[0], "appendix", "Approved software list", "قائمة البرمجيات المعتمدة"), (attachments[1], "other", "Acceptable use quick guide", "الدليل السريع للاستخدام المقبول") })
                db.Attachments.Add(new Attachment { Id = Guid.CreateVersion7(), VersionId = v4.Id, FileId = fileId, Kind = kind, TitleEn = en, TitleAr = ar, Sort = sort++, AddedBy = noura, AddedAt = now.AddDays(-3) });

            foreach (var (code, versionId) in drafts)
            {
                var d = (await docs.GetByCodeAsync(code, c))!;
                var tpl = await templates.GetActiveAsync(d.TypeCode, c);
                var content = tpl is null ? TemplateDocuments.Blank(d.MasterLanguage, StableKeys.New) : TemplateDocuments.Build(tpl, d.MasterLanguage, StableKeys.New);
                // A first purpose sentence so the draft isn't empty in the demo.
                var first = ContentModel.Children(ContentModel.Sections(content).First()).First(n => ContentModel.TypeOf(n) == ContentModel.Clause);
                first["content"] = new JsonArray(Text($"This document sets out how Nour Holding Co. manages {d.Title("en").ToLowerInvariant()}."));
                if (code == "PRC-OP-0008")
                {
                    // An AI-drafted clause waiting for the author's decision (BR-20), so the accept/reject flow has a draft to act on.
                    var section = ContentModel.Sections(content).First();
                    var clauses = section["content"]!.AsArray();
                    clauses.Insert(clauses.IndexOf(first) + 1, new JsonObject
                    {
                        ["type"] = "clause",
                        ["attrs"] = new JsonObject { ["stableKey"] = "ai-1", ["dir"] = "auto", ["aiSuggested"] = true, ["aiInteractionId"] = "seed-ai-0002" },
                        ["content"] = new JsonArray(Text("Each step lists the role responsible for it and the record it produces.")),
                    });
                }
                var variant = new ContentVariant
                {
                    Id = Guid.CreateVersion7(), DocumentId = d.Id, VersionId = versionId, Language = d.MasterLanguage, IsMaster = true, TemplateId = tpl?.Id,
                    ContentJson = content.ToJsonString(), ContentHash = Projection.Hash(content), SavedAt = now.AddDays(-6), SavedBy = d.OwnerId,
                };
                db.Variants.Add(variant);
                await Projection.ApplyAsync(db, variant, content, c);
            }
            audit.Record("aut.demo.seeded", "lib.document", tenant.Slug, after: new { drafts = drafts.Count + 1 });
        }, ct);

        // Noura and Saad both saved v4.0 (M04 co-editing): they're its editors for M08's segregation-of-duties check.
        await versions.RecordEditorsAsync(v4.Id, people.TryGetValue("u19", out var saadEditor) ? [noura, saadEditor] : [noura], now.AddDays(-2), ct);
        await seeding.FreezeAsync(v4.Id, new SeedVersionSpec("4.0", "major", "in_review", new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero),
            "New clause on generative AI tools; MFA on all systems; device loss reporting reduced to 1 hour.",
            "بند جديد لأدوات الذكاء الاصطناعي التوليدي، والمصادقة متعددة العوامل لكل الأنظمة، وتقليص مهلة الإبلاغ عن فقدان الأجهزة إلى ساعة.",
            "New clause on generative AI tools; MFA on all systems; device loss reporting reduced to 1 hour.",
            "بند جديد لأدوات الذكاء الاصطناعي التوليدي، والمصادقة متعددة العوامل لكل الأنظمة، وتقليص مهلة الإبلاغ عن فقدان الأجهزة إلى ساعة.",
            noura, "seed-ai-whatchanged-0001"), ct);

        await SeedLibraryVersionsAsync(sp, db, uow, docs, versions, seeding, lifecycle, templates, now, ct);
        await SeedApprovedRevisionAsync(sp, db, uow, docs, versions, seeding, now, ct);

        var indexer = sp.GetRequiredService<IDocumentIndexer>();
        try { foreach (var (code, _) in drafts) if (await docs.GetByCodeAsync(code, ct) is { } d) await indexer.ReindexAsync(d.Id, ct); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("Aut.Seed").LogWarning(e, "Re-indexing seeded drafts failed");
        }
    }

    /// <summary>
    /// STD-PR-0002 v1.4 (minor, approved) next to its published v1.3, built from the same content: M09 seeds it as the scheduled publication.
    /// The document stays Published (the revision is approved, not yet in force).
    /// </summary>
    private static async Task SeedApprovedRevisionAsync(IServiceProvider sp, AutDbContext db, IUnitOfWork uow, IDocumentCatalogue docs, IVersionCommands versions,
        IVersionSeeding seeding, DateTimeOffset now, CancellationToken ct)
    {
        var d = await docs.GetByCodeAsync(ScheduledRevisionCode, ct);
        var published = d is null ? null : await sp.GetRequiredService<IVersionQueries>().GetPublishedAsync(d.Id, ct);
        if (d is null || published is null) return;
        var source = await db.Variants.AsNoTracking().Where(v => v.VersionId == published.Id).ToListAsync(ct);
        if (source.Count == 0) return;
        var draft = await versions.CreateDraftAsync(d.Id, d.OwnerId, published.Label, published.Id, ct);
        await uow.ExecuteAsync(async c =>
        {
            foreach (var s in source)
                if (JsonNode.Parse(s.ContentJson) is JsonObject content)
                    await AddVariantAsync(db, d.Id, draft.Id, s.Language, s.IsMaster, content, d.OwnerId, now.AddDays(-5), c);
        }, ct);
        await seeding.FreezeAsync(draft.Id, new SeedVersionSpec("1.4", "minor", "approved", now.AddDays(-1),
            "Editorial fixes to the labelling examples.", "تصحيحات تحريرية في أمثلة الوسم."), ct);
    }

    private const string ScheduledRevisionCode = "STD-PR-0002";

    private static JsonObject AupContent(string lang, IReadOnlyDictionary<string, Guid> threads,
        (string SecKey, string SecStable, string En, string Ar, bool Mandatory, (string Key, string En, string Ar, bool Ai)[] Clauses)[]? data = null)
    {
        var sections = new JsonArray();
        foreach (var s in data ?? Aup)
        {
            var content = new JsonArray(new JsonObject
            {
                ["type"] = "heading", ["attrs"] = new JsonObject { ["level"] = 1 }, ["content"] = new JsonArray(Text(lang == "ar" ? s.Ar : s.En)),
            });
            foreach (var cl in s.Clauses)
            {
                var text = Text(lang == "ar" ? cl.Ar : cl.En);
                if (lang == "en" && threads.TryGetValue(cl.Key, out var thread))
                    text["marks"] = new JsonArray(new JsonObject { ["type"] = "comment", ["attrs"] = new JsonObject { ["threadId"] = thread.ToString() } });
                content.Add(new JsonObject
                {
                    ["type"] = "clause",
                    ["attrs"] = new JsonObject
                    {
                        ["stableKey"] = cl.Key, ["dir"] = "auto", ["aiSuggested"] = cl.Ai, ["aiInteractionId"] = cl.Ai ? "seed-ai-0001" : null,
                    },
                    ["content"] = (lang == "ar" ? cl.Ar : cl.En).Length == 0 ? new JsonArray() : new JsonArray(text),
                });
            }
            sections.Add(new JsonObject
            {
                ["type"] = "section",
                ["attrs"] = new JsonObject { ["key"] = s.SecKey, ["mandatory"] = s.Mandatory, ["stableKey"] = s.SecStable, ["guidanceEn"] = null, ["guidanceAr"] = null },
                ["content"] = content,
            });
        }
        return new JsonObject { ["type"] = "doc", ["content"] = sections };
    }

    private static async Task AddVariantAsync(AutDbContext db, Guid documentId, Guid versionId, string lang, bool master, JsonObject content, Guid savedBy,
        DateTimeOffset savedAt, CancellationToken ct)
    {
        var variant = new ContentVariant
        {
            Id = Guid.CreateVersion7(), DocumentId = documentId, VersionId = versionId, Language = lang, IsMaster = master,
            ContentJson = content.ToJsonString(), ContentHash = Projection.Hash(content), SavedAt = savedAt, SavedBy = savedBy,
        };
        db.Variants.Add(variant);
        await Projection.ApplyAsync(db, variant, content, ct);
    }

    /// <summary>
    /// One version per other library document, in the document's current state: published (and under-revision) documents get their
    /// published version from the imported clause text, retired and archived ones a retired/archived version, documents in review or
    /// approved a version in that state built from their type's template.
    /// </summary>
    private static async Task SeedLibraryVersionsAsync(IServiceProvider sp, AutDbContext db, IUnitOfWork uow, IDocumentCatalogue docs, IVersionCommands versions,
        IVersionSeeding seeding, IDocumentLifecycle lifecycle, TemplateService templates, DateTimeOffset now, CancellationToken ct)
    {
        var legacy = sp.GetRequiredService<ILegacyContentProvider>();
        foreach (var code in LibraryCodes)
        {
            var d = await docs.GetByCodeAsync(code, ct);
            if (d?.CurrentVersionLabel is not { } label || VersionLabelMajor(label) < 1) continue;
            var target = d.Status switch
            {
                DocumentStatuses.Published or DocumentStatuses.UnderRevision => "published",
                DocumentStatuses.Retired => "retired",
                DocumentStatuses.Archived => "archived",
                DocumentStatuses.InReview => "in_review",
                DocumentStatuses.Approved => "approved",
                _ => null,
            };
            if (target is null) continue;
            var at = d.EffectiveDate is { } e ? new DateTimeOffset(e.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero) : now.AddDays(-30);
            var old = await legacy.GetAsync(d.Id, ct);
            var tpl = await templates.GetActiveAsync(d.TypeCode, ct);
            if (code == PriorVersionDemoCode && old is { Clauses.Count: > 2 })
            {
                // A second document with history, so restore can be shown without an open revision (M05 demo step 5):
                // the prior minor version lacks the last clause the current one added.
                var prior = await versions.CreateDraftAsync(d.Id, d.OwnerId, null, null, ct);
                await uow.ExecuteAsync(async c =>
                {
                    foreach (var lang in SeedLanguages(d))
                    {
                        var content = PublishedDocuments.ToJson(old, lang);
                        if (content["content"] is JsonArray blocks && blocks.Count > 2) blocks.RemoveAt(blocks.Count - 1);
                        await AddVariantAsync(db, d.Id, prior.Id, lang, lang == d.MasterLanguage, content, d.OwnerId, at.AddDays(-97), c);
                    }
                }, ct);
                var priorLabel = PriorLabel(label);
                await seeding.FreezeAsync(prior.Id, new SeedVersionSpec(priorLabel, priorLabel.EndsWith(".0", StringComparison.Ordinal) ? "major" : "minor", "published", at.AddDays(-90),
                    "Clarified encryption key ownership.", "توضيح مسؤولية مفاتيح التشفير."), ct);
            }
            var draft = await versions.CreateDraftAsync(d.Id, d.OwnerId, null, null, ct);
            await uow.ExecuteAsync(async c =>
            {
                // Template-built languages share the master's stable keys (the translation aligns clause by clause, M06).
                var keys = new List<string>();
                foreach (var lang in SeedLanguages(d).OrderBy(l => l == d.MasterLanguage ? 0 : 1))
                {
                    var i = 0;
                    Func<string> key = lang == d.MasterLanguage ? () => { var k = StableKeys.New(); keys.Add(k); return k; } : () => i < keys.Count ? keys[i++] : StableKeys.New();
                    var content = old is { Clauses.Count: > 0 } ? PublishedDocuments.ToJson(old, lang)
                        : tpl is null ? TemplateDocuments.Blank(lang, key) : TemplateDocuments.Build(tpl, lang, key);
                    await AddVariantAsync(db, d.Id, draft.Id, lang, lang == d.MasterLanguage, content, d.OwnerId, at.AddDays(-7), c);
                }
            }, ct);
            var cls = label.EndsWith(".0", StringComparison.Ordinal) ? "major" : "minor";
            var frozen = await seeding.FreezeAsync(draft.Id, new SeedVersionSpec(label, cls, target, at, ViaRetired: target == "archived"), ct);
            if (target is "published" or "retired" or "archived") await lifecycle.SetVersionAsync(d.Id, label, frozen.Id, ct);
        }
    }

    /// <summary>Library document seeded with a prior version too (M05 restore demo).</summary>
    private const string PriorVersionDemoCode = "STD-IS-0004";

    private static string PriorLabel(string label)
    {
        var parts = label.TrimStart('v').Split('.');
        var major = int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
        var minor = parts.Length > 1 ? int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 0;
        return minor > 0 ? $"{major}.{minor - 1}" : $"{Math.Max(1, major - 1)}.0";
    }

    /// <summary>
    /// Languages a seeded library version gets: the master, plus the translations unless the document's translation is "missing"
    /// (M06 §11: those list Arabic as required but have no Arabic variant yet).
    /// </summary>
    private static IEnumerable<string> SeedLanguages(DocumentInfo d) =>
        d.Languages.Count == 0 ? [d.MasterLanguage] : d.Languages.Where(l => l == d.MasterLanguage || d.TranslationStatus != "missing");

    /// <summary>
    /// POL-IT-0012 v4.0 Arabic as the translator left it (M06 §11): 3.2 still has the v3.1 wording and 3.5 isn't translated yet, so the
    /// translation grid has a modified clause to update and a new clause to fill in.
    /// </summary>
    private static (string SecKey, string SecStable, string En, string Ar, bool Mandatory, (string Key, string En, string Ar, bool Ai)[] Clauses)[] AupV4Arabic() =>
        [.. Aup.Select(s => s with
        {
            Clauses = [.. s.Clauses.Select(c => c.Key switch { "c3-2" => (c.Key, c.En, C32OldAr, c.Ai), "c3-5" => (c.Key, c.En, "", false), _ => c })],
        })];

    private static int VersionLabelMajor(string label) => int.TryParse(label.TrimStart('v').Split('.')[0], out var m) ? m : 0;

    private static JsonObject Text(string t) => new() { ["type"] = "text", ["text"] = t };
}
