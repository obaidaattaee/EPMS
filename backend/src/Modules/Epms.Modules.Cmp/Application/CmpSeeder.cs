using System.Text.Json;
using Epms.Kernel.Data;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Cmp.Domain;
using Epms.Modules.Cmp.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Cmp.Application;

/// <summary>
/// M15 §11 for the demo tenant: the four sample frameworks of the mockup (marked "(sample)": no regulatory text ships, OI-05), their domains with
/// the mockup's control counts, the listed controls with their documents, sample fillers so every domain's covered/total matches the mockup under
/// the real coverage rules, a CSCF v1.0 predecessor with its change log, 4 equivalences, 4 AI suggestions and 12 months of snapshots.
/// </summary>
internal static class CmpSeeder
{
    private sealed record Dom(string En, string Ar, int C, int M, string Letter);
    private sealed record Fw(string Key, string En, string Ar, string Short, string Version, string AuthEn, string AuthAr, bool Active, string Color, string Kind,
        Dom[] Domains);
    private sealed record Ctl(string Fw, string Code, int Domain, string En, string Ar, string[] Docs, string Coverage);

    private static readonly Fw[] Frameworks =
    [
        new("f1", "Cybersecurity Controls Framework (sample)", "إطار ضوابط الأمن السيبراني (نموذج)", "CSCF", "2.0", "National regulator (sample)", "الجهة التنظيمية (نموذج)",
            true, "#00684A", FrameworkKinds.Regulatory,
            [new("Governance", "الحوكمة", 12, 11, "1"), new("Defense", "التحصين", 20, 16, "2"), new("Resilience", "الصمود", 8, 5, "3"),
             new("Third-party", "الأطراف الخارجية", 6, 3, "4"), new("Cloud", "الحوسبة السحابية", 8, 4, "5")]),
        new("f2", "Personal Data Protection (sample)", "حماية البيانات الشخصية (نموذج)", "PDP", "1.0", "Data authority (sample)", "جهة البيانات (نموذج)", true, "#016BF8",
            FrameworkKinds.Regulatory,
            [new("Principles", "المبادئ", 8, 7, "1"), new("Data subject rights", "حقوق أصحاب البيانات", 6, 5, "2"), new("Security", "الأمن", 5, 4, "3"),
             new("Transfers", "النقل", 4, 1, "4"), new("Breach handling", "معالجة الاختراقات", 3, 3, "5")]),
        new("f3", "Internal IT Control Set", "مجموعة ضوابط التقنية الداخلية", "ITC", "3.0", "Nour Holding Co.", "شركة نور القابضة", true, "#00869B", FrameworkKinds.Internal,
            [new("Access", "الصلاحيات", 10, 10, "A"), new("Change", "التغيير", 6, 6, "C"), new("Operations", "العمليات", 8, 6, "O"), new("Backup", "النسخ الاحتياطي", 4, 3, "B"),
             new("Monitoring", "المراقبة", 6, 4, "M")]),
        new("f4", "Quality Management (sample)", "إدارة الجودة (نموذج)", "QMS", "1.0", "Standards body (sample)", "جهة معايير (نموذج)", false, "#00A35C", FrameworkKinds.Regulatory,
            [new("Context", "السياق", 5, 0, "1"), new("Leadership", "القيادة", 6, 1, "2"), new("Operation", "التشغيل", 9, 0, "3")]),
    ];

    private static readonly Ctl[] Listed =
    [
        new("f1", "CSC-1-1", 0, "Cybersecurity policy is documented and approved", "توثيق سياسة الأمن السيبراني واعتمادها", ["POL-IS-0001"], "full"),
        new("f1", "CSC-1-2", 0, "Roles and responsibilities are defined", "تحديد الأدوار والمسؤوليات", ["POL-IS-0001"], "full"),
        new("f1", "CSC-1-3", 0, "Policies are reviewed periodically", "مراجعة السياسات دورياً", ["POL-IS-0001", "POL-IT-0012"], "full"),
        new("f1", "CSC-1-4", 0, "Cybersecurity awareness programme", "برنامج التوعية بالأمن السيبراني", ["POL-IT-0012"], "partial"),
        new("f1", "CSC-2-1", 1, "Identity and access management", "إدارة الهويات والصلاحيات", ["PRC-IT-0014", "STD-IS-0004"], "full"),
        new("f1", "CSC-2-2", 1, "Multi-factor authentication for remote access", "المصادقة متعددة العوامل للوصول عن بعد", ["STD-IS-0004", "POL-IT-0012"], "full"),
        new("f1", "CSC-2-3", 1, "Cryptography standards", "معايير التشفير", ["STD-IS-0002"], "full"),
        new("f1", "CSC-2-4", 1, "Secure software development", "التطوير الآمن للبرمجيات", ["GDL-IS-0003"], "partial"),
        new("f1", "CSC-2-5", 1, "Email and web protection", "حماية البريد والويب", [], "none"),
        new("f1", "CSC-2-6", 1, "Data classification and handling", "تصنيف البيانات والتعامل معها", ["STD-PR-0002", "POL-IT-0012"], "full"),
        new("f1", "CSC-3-1", 2, "Incident management", "إدارة الحوادث", ["PRC-IS-0007"], "full"),
        new("f1", "CSC-3-2", 2, "Business continuity", "استمرارية الأعمال", ["POL-OP-0003"], "partial"),
        new("f1", "CSC-3-3", 2, "Backup and restore testing", "اختبار النسخ والاستعادة", [], "none"),
        new("f1", "CSC-4-1", 3, "Third-party security requirements", "متطلبات أمن الأطراف الخارجية", ["PRC-OP-0008"], "partial"),
        new("f1", "CSC-4-2", 3, "Outsourcing risk assessment", "تقييم مخاطر الإسناد", [], "none"),
        new("f1", "CSC-5-1", 4, "Cloud service security", "أمن الخدمات السحابية", ["STD-IT-0010"], "partial"),
        new("f2", "PDP-1-1", 0, "Lawful basis for processing", "الأساس النظامي للمعالجة", ["POL-PR-0002"], "full"),
        new("f2", "PDP-2-1", 1, "Data subject access requests", "طلبات وصول أصحاب البيانات", ["PRC-PR-0004"], "full"),
        new("f2", "PDP-3-1", 2, "Security of personal data", "أمن البيانات الشخصية", ["STD-PR-0002", "STD-IS-0002"], "full"),
        new("f2", "PDP-4-1", 3, "Cross-border transfer safeguards", "ضمانات النقل خارج الحدود", [], "none"),
        new("f3", "ITC-A-01", 0, "Joiner-mover-leaver access reviews", "مراجعة صلاحيات الانضمام والتنقل والمغادرة", ["PRC-IT-0014"], "full"),
        new("f3", "ITC-C-01", 1, "Change approval board", "مجلس اعتماد التغييرات", ["POL-IS-0001"], "partial"),
        new("f3", "ITC-O-03", 2, "Privileged account monitoring", "مراقبة الحسابات المميزة", ["STD-IS-0004"], "full"),
        new("f3", "ITC-B-02", 3, "Backup retention schedule", "جدول الاحتفاظ بالنسخ الاحتياطية", ["STD-IT-0011"], "partial"),
    ];

    /// <summary>Published documents that sample filler controls map to, per framework (so filler coverage counts under the real rules).</summary>
    private static readonly Dictionary<string, string[]> FillerDocs = new()
    {
        ["f1"] = ["POL-IS-0001", "STD-IS-0004", "POL-IT-0012", "PRC-IS-0007", "STD-IS-0002", "POL-OP-0003"],
        ["f2"] = ["POL-PR-0002", "PRC-PR-0004", "STD-PR-0002"],
        ["f3"] = ["POL-IS-0001", "STD-IS-0004", "POL-IT-0012"],
        ["f4"] = ["POL-OP-0003"],
    };

    private static readonly (string A, string B, string En, string Ar)[] Equivalences =
    [
        ("CSC-2-1", "ITC-A-01", "Same requirement — access management", "نفس المتطلب — إدارة الصلاحيات"),
        ("CSC-2-3", "PDP-3-1", "Encryption of personal data", "تشفير البيانات الشخصية"),
        ("CSC-3-1", "PDP-3-1", "Incident & breach handling", "معالجة الحوادث والاختراقات"),
        ("CSC-2-6", "PDP-3-1", "Data classification", "تصنيف البيانات"),
    ];

    private static readonly (string Doc, string Clause, string En, string Ar, string Control, decimal Conf)[] Suggestions =
    [
        ("POL-IT-0012", "3.5", "Approved AI tools only", "أدوات ذكاء اصطناعي معتمدة فقط", "CSC-1-4", 92),
        ("POL-IT-0012", "3.6", "Report lost devices", "الإبلاغ عن فقدان الأجهزة", "CSC-3-1", 88),
        ("STD-IT-0011", "2.1", "Retention schedule", "جدول الاحتفاظ", "CSC-3-3", 76),
        ("STD-IS-0002", "1.1", "Encryption requirements across the organisation", "متطلبات التشفير على مستوى المنشأة", "PDP-3-1", 64),
    ];

    private static readonly int[] TrendPct = [58, 60, 61, 63, 64, 66, 68, 70, 71, 72, 74, 75];

    public static async Task SeedAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        var db = sp.GetRequiredService<CmpDbContext>();
        var uow = sp.GetRequiredService<IUnitOfWork>();
        if (!await db.Settings.AnyAsync(ct))
            await uow.ExecuteAsync(async c => { db.Settings.Add(new CmpSettings()); await db.SaveChangesAsync(c); }, ct);
        if (tenant.Slug != "nour" || await db.Frameworks.AnyAsync(ct)) return;

        var docs = sp.GetRequiredService<IDocumentCatalogue>();
        var users = sp.GetRequiredService<IUserDirectory>();
        var versions = sp.GetRequiredService<IVersionQueries>();
        var clauses = sp.GetRequiredService<IClauseReader>();
        var tags = sp.GetRequiredService<TagSync>();
        var now = sp.GetRequiredService<IClock>().UtcNow;
        var lina = (await users.FindAsync("lina.haddad@nour.example", 2, ct)).FirstOrDefault()?.Id ?? Guid.Empty;

        var codes = Listed.SelectMany(l => l.Docs).Concat(FillerDocs.Values.SelectMany(x => x)).Concat(Suggestions.Select(s => s.Doc))
            .Concat(["STD-IT-0010", "STD-IS-0004", "POL-IS-0001"]).Distinct();
        var docByCode = new Dictionary<string, DocumentInfo>();
        foreach (var code in codes) if (await docs.GetByCodeAsync(code, ct) is { } d) docByCode[code] = d;
        var published = (await docs.ListBriefsAsync([DocumentStatuses.Published, DocumentStatuses.UnderRevision], null, ct)).Select(b => b.Id).ToHashSet();

        await uow.ExecuteAsync(async c =>
        {
            var fwIds = new Dictionary<string, Framework>();
            var domIds = new Dictionary<(string, int), FrameworkDomain>();
            var ctlByCode = new Dictionary<string, Control>();
            var mappings = new List<Mapping>();
            var created = new DateTimeOffset(2025, 1, 15, 9, 0, 0, TimeSpan.Zero);

            foreach (var (f, i) in Frameworks.Select((f, i) => (f, i)))
            {
                var fw = new Framework
                {
                    Id = Guid.CreateVersion7(), Key = f.Key, Short = f.Short, NameEn = f.En, NameAr = f.Ar, AuthorityEn = f.AuthEn, AuthorityAr = f.AuthAr, Version = f.Version,
                    Kind = f.Kind, Color = f.Color, Active = f.Active, CreatedBy = lina, CreatedAt = f.Key == "f1" ? new DateTimeOffset(2026, 11, 12, 9, 0, 0, TimeSpan.Zero) : created.AddDays(i),
                };
                fwIds[f.Key] = fw;
                db.Frameworks.Add(fw);
                foreach (var (d, di) in f.Domains.Select((d, di) => (d, di)))
                {
                    var dom = new FrameworkDomain { Id = Guid.CreateVersion7(), FrameworkId = fw.Id, Code = ImportRules.DomainCode(d.En), NameEn = d.En, NameAr = d.Ar, Sort = di };
                    domIds[(f.Key, di)] = dom;
                    db.Domains.Add(dom);
                }
            }
            await db.SaveChangesAsync(c);

            Mapping Map(Control ctl, string docCode, string coverage, DateTimeOffset at) => new()
            {
                Id = Guid.CreateVersion7(), ControlId = ctl.Id, DocumentId = docByCode[docCode].Id, Coverage = coverage, MappedBy = lina, MappedAt = at,
            };

            // Listed controls and their documents (document-level mappings; the mockup's coverage is the mapping level).
            var sort = 0;
            foreach (var l in Listed)
            {
                var fw = fwIds[l.Fw];
                var ctl = new Control
                {
                    Id = Guid.CreateVersion7(), FrameworkId = fw.Id, DomainId = domIds[(l.Fw, l.Domain)].Id, Code = l.Code, TitleEn = l.En, TitleAr = l.Ar,
                    TextEn = "Sample requirement text entered by the tenant (placeholder).", TextAr = "نص متطلب نموذجي أدخلته المنشأة (للعرض).", Sort = sort++,
                };
                ctlByCode[l.Code] = ctl;
                db.Controls.Add(ctl);
                foreach (var (doc, k) in l.Docs.Select((d, k) => (d, k)))
                    if (docByCode.ContainsKey(doc)) mappings.Add(Map(ctl, doc, l.Coverage == "none" ? "partial" : l.Coverage, created.AddDays(40 + sort + k)));
            }

            // Sample fillers: enough controls per domain for the mockup's totals, and enough mapped ones that the covered count (published
            // documents only, equivalence counted) equals the mockup's.
            var equivalencePairs = Equivalences.Select(e => (ctlByCode[e.A].Id, ctlByCode[e.B].Id)).ToList();
            bool Covered(Control ctl)
            {
                if (mappings.Any(m => m.ControlId == ctl.Id && published.Contains(m.DocumentId))) return true;
                foreach (var (a, b) in equivalencePairs)
                {
                    var other = a == ctl.Id ? b : b == ctl.Id ? a : Guid.Empty;
                    if (other != Guid.Empty && mappings.Any(m => m.ControlId == other && published.Contains(m.DocumentId))) return true;
                }
                return false;
            }
            foreach (var f in Frameworks)
            {
                var fw = fwIds[f.Key];
                var pool = FillerDocs[f.Key].Where(docByCode.ContainsKey).ToList();
                foreach (var (d, di) in f.Domains.Select((d, di) => (d, di)))
                {
                    var listed = ctlByCode.Values.Where(x => x.FrameworkId == fw.Id && x.DomainId == domIds[(f.Key, di)].Id).ToList();
                    var covered = listed.Count(Covered);
                    var fillers = Math.Max(0, d.C - listed.Count);
                    var toMap = Math.Clamp(d.M - covered, 0, fillers);
                    var next = listed.Count + 1;
                    for (var k = 0; k < fillers; k++, next++)
                    {
                        var code = f.Short switch
                        {
                            "ITC" => $"ITC-{d.Letter}-{next:00}",
                            "CSCF" => $"CSC-{d.Letter}-{next}",
                            _ => $"{f.Short}-{d.Letter}-{next}",
                        };
                        while (ctlByCode.ContainsKey(code)) code += "a";
                        var ctl = new Control
                        {
                            Id = Guid.CreateVersion7(), FrameworkId = fw.Id, DomainId = domIds[(f.Key, di)].Id, Code = code,
                            TitleEn = $"{d.En} requirement {next} (sample)", TitleAr = $"متطلب {d.Ar} {next} (نموذج)",
                            TextEn = "Sample requirement text entered by the tenant (placeholder).", TextAr = "نص متطلب نموذجي أدخلته المنشأة (للعرض).", Sort = sort++,
                        };
                        ctlByCode[code] = ctl;
                        db.Controls.Add(ctl);
                        if (k < toMap && pool.Count > 0)
                            mappings.Add(Map(ctl, pool[(di + k) % pool.Count], k % 3 == 2 ? "partial" : "full", created.AddDays(60 + sort)));
                    }
                }
            }
            await db.SaveChangesAsync(c);

            // One clause-level mapping, as in the editor demo: POL-IT-0012 §3.2 → CSC-2-2 (full).
            if (docByCode.TryGetValue("POL-IT-0012", out var aup) && await versions.GetPublishedAsync(aup.Id, c) is { } pv
                && (await clauses.GetClausesAsync(pv.Id, aup.MasterLanguage, c)).FirstOrDefault(x => x.Number == "3.2" && !x.Heading) is { } cl)
            {
                var docLevel = mappings.FirstOrDefault(m => m.ControlId == ctlByCode["CSC-2-2"].Id && m.DocumentId == aup.Id);
                if (docLevel is not null) { docLevel.ClauseStableKey = cl.StableKey; docLevel.ClauseNumber = cl.Number; }
            }
            db.Mappings.AddRange(mappings);
            await db.SaveChangesAsync(c);

            foreach (var e in Equivalences)
                db.Equivalences.Add(new Equivalence
                {
                    Id = Guid.CreateVersion7(), ControlA = ctlByCode[e.A].Id, ControlB = ctlByCode[e.B].Id, BasisEn = e.En, BasisAr = e.Ar, CreatedBy = lina, CreatedAt = created.AddDays(90),
                });

            // CSCF v1.0 (superseded) and the v1.0 → v2.0 change log of the mockup.
            var v2 = fwIds["f1"];
            var v1 = new Framework
            {
                Id = Guid.CreateVersion7(), Key = "f1", Short = "CSCF", NameEn = v2.NameEn, NameAr = v2.NameAr, AuthorityEn = v2.AuthorityEn, AuthorityAr = v2.AuthorityAr,
                Version = "1.0", Kind = v2.Kind, Color = v2.Color, Active = true, SupersededById = v2.Id, CreatedBy = lina, CreatedAt = created.AddDays(-200),
            };
            db.Frameworks.Add(v1);
            await db.SaveChangesAsync(c);
            v2.PredecessorId = v1.Id;
            var v1Domains = Frameworks[0].Domains.Select((d, di) => new FrameworkDomain
            {
                Id = Guid.CreateVersion7(), FrameworkId = v1.Id, Code = ImportRules.DomainCode(d.En), NameEn = d.En, NameAr = d.Ar, Sort = di,
            }).ToList();
            db.Domains.AddRange(v1Domains);
            var s1 = 0;
            foreach (var l in Listed.Where(l => l.Fw == "f1" && l.Code != "CSC-5-1"))
                db.Controls.Add(new Control
                {
                    Id = Guid.CreateVersion7(), FrameworkId = v1.Id, DomainId = v1Domains[l.Domain].Id, Code = l.Code, Sort = s1++,
                    TitleEn = l.Code == "CSC-2-2" ? "MFA for remote administrative access" : l.En, TitleAr = l.Code == "CSC-2-2" ? "المصادقة الثنائية للوصول الإداري عن بعد" : l.Ar,
                });
            var dialUp = new Control
            {
                Id = Guid.CreateVersion7(), FrameworkId = v1.Id, DomainId = v1Domains[1].Id, Code = "CSC-2-9", Sort = s1, TitleEn = "Legacy dial-up access",
                TitleAr = "الوصول عبر الاتصال الهاتفي القديم",
            };
            db.Controls.Add(dialUp);
            await db.SaveChangesAsync(c);
            if (docByCode.TryGetValue("POL-IS-0001", out var isp))
                db.Mappings.Add(new Mapping { Id = Guid.CreateVersion7(), ControlId = dialUp.Id, DocumentId = isp.Id, Coverage = "full", MappedBy = lina, MappedAt = created.AddDays(-150) });
            (string Change, string Code, string En, string Ar, string Doc, object Diff)[] changes =
            [
                ("added", "CSC-5-1", "Cloud service security", "أمن الخدمات السحابية", "STD-IT-0010", new { }),
                ("changed", "CSC-2-2", "MFA for remote access (scope widened)", "المصادقة الثنائية للوصول عن بعد (توسيع النطاق)", "STD-IS-0004",
                    new { titleEn = new[] { "MFA for remote administrative access", "Multi-factor authentication for remote access" } }),
                ("removed", "CSC-2-9", "Legacy dial-up access", "الوصول عبر الاتصال الهاتفي القديم", "POL-IS-0001", new { }),
            ];
            foreach (var ch in changes)
                db.Changes.Add(new FrameworkChange
                {
                    Id = Guid.CreateVersion7(), FrameworkId = v2.Id, PredecessorId = v1.Id, Change = ch.Change, ControlCode = ch.Code, TitleEn = ch.En, TitleAr = ch.Ar,
                    Diff = JsonSerializer.Serialize(ch.Diff, JsonSerializerOptions.Web),
                    ImpactedDocumentIds = docByCode.TryGetValue(ch.Doc, out var d) ? [d.Id] : [], CreatedAt = v2.CreatedAt,
                });

            // AI suggestions (as if from M22, model "seed").
            foreach (var s in Suggestions)
            {
                if (!docByCode.TryGetValue(s.Doc, out var d)) continue;
                string? key = null;
                // The clause the excerpt quotes, in the version the editor shows (POL-IT-0012's §3.5 is new in v4.0, under review).
                if (await WorkingVersion.ResolveAsync(versions, d.Id, c) is { } v)
                    key = (await clauses.GetClausesAsync(v, d.MasterLanguage, c)).FirstOrDefault(x => x.Number == s.Clause && !x.Heading)?.StableKey;
                db.Suggestions.Add(new MappingSuggestion
                {
                    Id = Guid.CreateVersion7(), DocumentId = d.Id, ClauseStableKey = key, ClauseNumber = s.Clause, ExcerptEn = s.En, ExcerptAr = s.Ar,
                    ControlId = ctlByCode[s.Control].Id, Confidence = s.Conf, Model = "seed", CreatedAt = now.AddDays(-2),
                });
            }

            // 12 monthly snapshots shaped like M.trends.coverage (scaled per framework); the nightly job adds today's from here on.
            var today = DateOnly.FromDateTime(now.UtcDateTime);
            foreach (var (f, fw) in Frameworks.Select(f => (f, fwIds[f.Key])))
            {
                var total = f.Domains.Sum(d => d.C);
                var target = f.Domains.Sum(d => d.M);
                for (var k = 0; k < TrendPct.Length; k++)
                {
                    var date = new DateOnly(today.Year, today.Month, 1).AddMonths(k - TrendPct.Length);
                    var mapped = (int)Math.Round(target * TrendPct[k] / 75.0);
                    db.Snapshots.Add(new CoverageSnapshot
                    {
                        FrameworkId = fw.Id, Date = date, Controls = total, Mapped = Math.Min(mapped, total), Full = (int)(Math.Min(mapped, total) * 0.7),
                        Partial = Math.Min(mapped, total) - (int)(Math.Min(mapped, total) * 0.7),
                    });
                }
            }
            await db.SaveChangesAsync(c);
        }, ct);

        await uow.ExecuteAsync(async c =>
        {
            // Lib tags follow the mappings; documents the mockup tagged with no mapping behind them lose the tag.
            var mapped = await db.Mappings.Select(m => m.DocumentId).Distinct().ToListAsync(c);
            var all = await docs.ListIdsAsync(c);
            var tagged = (await docs.GetManyAsync(all, c)).Where(d => d.FrameworkIds.Count > 0).Select(d => d.Id);
            await tags.SyncAsync(mapped.Concat(tagged), c);
            await sp.GetRequiredService<CoverageService>().RecomputeAsync(c);
        }, ct);
    }
}
