using System.Text;
using Epms.Kernel.Files;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Vio.Domain;
using Epms.Modules.Vio.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Epms.Modules.Vio.Application;

/// <summary>
/// M16 §11. Every tenant: the six categories and settings (anonymity on). The demo tenant also gets the six mockup cases (investigator u08,
/// u35 on two of them), Sara's two named reports, and closed cases over the last 12 months matching the shape of M.trends.violations.
/// The demo keys are dev-only and printed in the seed log.
/// </summary>
internal static class VioSeeder
{
    private static readonly (string Key, string En, string Ar)[] Categories =
    [
        ("conflict_of_interest", "Conflict of interest", "تعارض مصالح"), ("data_misuse", "Data misuse", "إساءة استخدام البيانات"),
        ("harassment", "Harassment", "تحرش"), ("gifts_hospitality", "Gifts & hospitality", "الهدايا والضيافة"),
        ("acceptable_use", "Acceptable use", "الاستخدام المقبول"), ("expense_fraud", "Expense fraud", "احتيال في المصروفات"),
    ];

    private sealed record Mock(string Key, string Category, string Doc, bool Anon, string? Reporter, string Opened, string Status, string Severity, string Description);

    private static readonly Mock[] Cases =
    [
        new("VC-7K2P-91", "conflict_of_interest", "POL-LG-0006", true, null, "2026-11-29", "triage", "high",
            "A procurement officer appears to have approved purchase orders for a supplier owned by a close relative, without declaring the relationship. This has happened at least three times in the last quarter."),
        new("VC-3M8Q-44", "data_misuse", "POL-PR-0002", false, "u01", "2026-11-18", "investigating", "high",
            "A colleague exported the full customer list to a personal e-mail address before going on leave."),
        new("VC-9T4L-07", "harassment", "POL-HR-0003", true, null, "2026-11-02", "investigating", "critical",
            "A team lead repeatedly makes demeaning remarks to junior staff in meetings."),
        new("VC-2B6N-63", "gifts_hospitality", "POL-LG-0004", false, "u01", "2026-10-11", "closed_sub", "medium",
            "A vendor paid for a weekend trip for two members of the procurement team during a tender."),
        new("VC-5H1R-28", "acceptable_use", "POL-IT-0012", true, null, "2026-12-02", "new", "low",
            "Someone shares a single admin password for the design tools across the whole team."),
        new("VC-8W3D-15", "expense_fraud", "POL-FN-0005", false, "u13", "2026-09-21", "closed_unsub", "medium",
            "Taxi receipts on an expense claim look duplicated across two months."),
    ];

    /// <summary>Opened per month Jan–Dec 2026 = M.trends.violations [2,1,3,2,2,4,3,2,3,2,4,3] minus the mockup cases opened in that month.</summary>
    private static readonly int[] History = [2, 1, 3, 2, 2, 4, 3, 2, 2, 1, 1, 2];

    private static readonly Dictionary<string, string> Emails = new()
    {
        ["u01"] = "sara.alqahtani@nour.example", ["u08"] = "majed.alghamdi@nour.example", ["u35"] = "haya.alsaleh@nour.example",
        ["u13"] = "mona.alshammari@nour.example",
    };

    public static async Task SeedAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        var db = sp.GetRequiredService<VioDbContext>();
        var scope = sp.GetRequiredService<VioScope>();
        var users = sp.GetRequiredService<IUserDirectory>();
        var now = sp.GetRequiredService<IClock>().UtcNow;
        var people = new Dictionary<string, Guid>();
        if (tenant.Slug == "nour")
            foreach (var (handle, email) in Emails)
                if ((await users.FindAsync(email, 5, ct)).FirstOrDefault(u => u.Email.Equals(email, StringComparison.OrdinalIgnoreCase)) is { } u) people[handle] = u.Id;

        var fresh = await scope.AsSystemAsync(async c =>
        {
            if (await db.Categories.AnyAsync(c)) return false;
            var sort = 10;
            foreach (var (key, en, ar) in Categories)
                db.Categories.Add(new Category { Id = Guid.CreateVersion7(), Key = key, NameEn = en, NameAr = ar, Active = true, Sort = (sort += 10) - 10 });
            db.Settings.Add(new VioSettings
            {
                AnonymousEnabled = true, ExternalEnabled = true, UpdatedAt = now,
                IntakeUserIds = people.TryGetValue("u08", out var u08) ? [u08] : [],
                ItsmFields = ["ref", "category", "status", "severity", "opened_at"],
            });
            return true;
        }, ct);
        if (!fresh || tenant.Slug != "nour" || !people.ContainsKey("u08")) return;
        await SeedCasesAsync(sp, db, scope, people, now, ct);
    }

    private static async Task SeedCasesAsync(IServiceProvider sp, VioDbContext db, VioScope scope, Dictionary<string, Guid> people, DateTimeOffset now, CancellationToken ct)
    {
        var cipher = sp.GetRequiredService<CaseCipher>();
        var documents = sp.GetRequiredService<IDocumentCatalogue>();
        var files = sp.GetRequiredService<IFileService>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("Epms.Modules.Vio.Seed");
        var (lookupKeyId, lookupSecret) = await cipher.CurrentKeyAsync(ct);
        var u08 = people["u08"];
        var docIds = new Dictionary<string, Guid?>();
        foreach (var code in Cases.Select(m => m.Doc).Distinct()) docIds[code] = (await documents.GetByCodeAsync(code, ct))?.Id;

        // Argon2 outside the transaction (tens of milliseconds each).
        var mockHashes = Cases.ToDictionary(m => m.Key, m => KeyHashing.Hash(CaseKeys.Normalise(m.Key)));
        var historyKeys = Enumerable.Range(0, History.Sum()).Select(_ => CaseKeys.Generate()).ToList();
        var historyHashes = historyKeys.Select(k => KeyHashing.Hash(CaseKeys.Normalise(k))).ToList();
        var evidence = new List<Guid>
        {
            await files.StoreGeneratedAsync("vio", null, "purchase-orders-q3.csv", "text/csv",
                Encoding.UTF8.GetBytes("po,date,supplier,amount\nPO-88121,2026-09-04,4471,18400\nPO-88907,2026-10-15,4471,22950\nPO-89533,2026-11-22,4471,9700\n"), ct),
            await files.StoreGeneratedAsync("vio", null, "supplier-registry-extract.txt", "text/plain",
                Encoding.UTF8.GetBytes("Supplier 4471 — registered owner shares a family name with the approving officer.\n"), ct),
        };

        await scope.AsSystemAsync(async c =>
        {
            var cats = await db.Categories.ToDictionaryAsync(x => x.Key, x => x.Id, c);
            var counter = 0;
            async Task<Case> AddCase(string key, string hash, string category, string? docCode, bool anon, Guid? reporter, DateTimeOffset opened, string status,
                string? severity, string description, Guid? investigator)
            {
                var closed = CaseStatus.IsClosed(status);
                var row = new Case
                {
                    Id = Guid.CreateVersion7(), Ref = $"CASE-{++counter:0000}", KeyHint = CaseKeys.Hint(key), KeyClear = anon ? null : key, Anonymous = anon,
                    ReporterId = anon ? null : reporter, CategoryId = cats[category], DocumentId = docCode is null ? null : docIds.GetValueOrDefault(docCode),
                    DocumentCode = docCode, Description = await cipher.EncryptAsync(description, c), Status = status, Severity = severity, InvestigatorId = investigator,
                    OpenedAt = anon ? Coarse.Hour(opened) : opened, LastActivityAt = anon ? Coarse.Hour(opened) : opened,
                };
                db.Cases.Add(row);
                db.Keys.Add(new CaseKey { CaseId = row.Id, LookupKeyId = lookupKeyId, Lookup = KeyHashing.Lookup(lookupSecret, CaseKeys.Normalise(key)), KeyHash = hash, CreatedAt = row.OpenedAt });
                var path = status switch
                {
                    CaseStatus.New => new[] { CaseStatus.New },
                    CaseStatus.Triage => [CaseStatus.New, CaseStatus.Triage],
                    CaseStatus.Investigating => [CaseStatus.New, CaseStatus.Triage, CaseStatus.Investigating],
                    _ => [CaseStatus.New, CaseStatus.Triage, CaseStatus.Investigating, status],
                };
                if (closed)
                {
                    var end = row.OpenedAt.AddDays(9 + counter % 10);
                    row.ClosedAt = end > now ? now.AddHours(-2) : end;
                    row.OutcomeFinding = await cipher.EncryptAsync(status == CaseStatus.ClosedSub ? "Allegation confirmed; referred to HR." : "No evidence found after review.", c);
                }
                DateTimeOffset[] times = [row.OpenedAt, row.OpenedAt.AddDays(1), row.OpenedAt.AddDays(3), row.ClosedAt ?? row.OpenedAt.AddDays(4)];
                string? from = null;
                for (var i = 0; i < path.Length; i++)
                {
                    db.History.Add(new StatusHistory { Id = Guid.CreateVersion7(), CaseId = row.Id, FromStatus = from, ToStatus = path[i], ByUser = from is null ? null : investigator, At = times[i] });
                    from = path[i];
                }
                return row;
            }

            // The six mockup cases.
            var rows = new Dictionary<string, Case>();
            foreach (var m in Cases)
            {
                var opened = DateTimeOffset.Parse(m.Opened + "T09:20:00+03:00", System.Globalization.CultureInfo.InvariantCulture).ToUniversalTime();
                var row = await AddCase(m.Key, mockHashes[m.Key], m.Category, m.Doc, m.Anon, m.Reporter is { } r ? people.GetValueOrDefault(r) : null, opened, m.Status, m.Severity, m.Description, u08);
                rows[m.Key] = row;
                db.Members.Add(new CaseMember { CaseId = row.Id, UserId = u08, Role = CaseRoles.Lead, AddedAt = row.OpenedAt });
            }
            if (people.TryGetValue("u35", out var u35))
                foreach (var k in new[] { "VC-7K2P-91", "VC-9T4L-07" })
                    db.Members.Add(new CaseMember { CaseId = rows[k].Id, UserId = u35, Role = CaseRoles.Member, AddedBy = u08, AddedAt = rows[k].OpenedAt.AddDays(1) });

            // VC-7K2P-91: the three messages of case.html (team, reporter, team), two private notes and two evidence files.
            var first = rows["VC-7K2P-91"];
            var day = first.OpenedAt;
            (string Dir, string Text, int Hours)[] thread =
            [
                (MessageDirection.TeamToReporter, "Thank you for reporting. Can you share the approximate dates of the purchase orders?", 5),
                (MessageDirection.ReporterToTeam, "Early September, mid October and last week.", 26),
                (MessageDirection.TeamToReporter, "Received — we are reviewing. Please check back with your case key.", 50),
            ];
            foreach (var (dir, text, hours) in thread)
            {
                var at = day.AddHours(hours);
                db.Messages.Add(new Message
                {
                    Id = Guid.CreateVersion7(), CaseId = first.Id, Direction = dir, AuthorUserId = dir == MessageDirection.TeamToReporter ? u08 : null,
                    Body = await cipher.EncryptAsync(text, c), CreatedAt = dir == MessageDirection.ReporterToTeam ? Coarse.Hour(at) : at, ReadAt = at.AddHours(1),
                });
            }
            db.Notes.Add(new Note { Id = Guid.CreateVersion7(), CaseId = first.Id, AuthorId = u08, Body = await cipher.EncryptAsync("3 POs confirmed in ERP for supplier #4471.", c), CreatedAt = day.AddHours(30) });
            db.Notes.Add(new Note { Id = Guid.CreateVersion7(), CaseId = first.Id, AuthorId = u35 != Guid.Empty ? u35 : u08, Body = await cipher.EncryptAsync("No COI declaration on file for 2026.", c), CreatedAt = day.AddHours(52) });
            foreach (var f in evidence)
                db.Evidence.Add(new Evidence { Id = Guid.CreateVersion7(), CaseId = first.Id, FileId = f, UploadedBySide = "reporter", CreatedAt = first.OpenedAt });

            // Closed history over the last 12 months (no team today: handled by people who have since moved on). Expense fraud stays rare so
            // the k-anonymity merge is visible in the trend report.
            string[] rotation = ["conflict_of_interest", "data_misuse", "acceptable_use", "gifts_hospitality", "harassment", "acceptable_use", "data_misuse", "conflict_of_interest"];
            string[] docs = ["POL-LG-0006", "POL-PR-0002", "POL-IT-0012", "POL-LG-0004", "POL-HR-0003", "POL-IT-0012", "POL-PR-0002", "POL-LG-0006"];
            var n = 0;
            for (var month = 0; month < 12; month++)
                for (var i = 0; i < History[month]; i++, n++)
                {
                    var category = n == 11 ? "expense_fraud" : rotation[n % rotation.Length];
                    var doc = n == 11 ? "POL-FN-0005" : docs[n % docs.Length];
                    if (!docIds.ContainsKey(doc)) docIds[doc] = null;
                    var opened = new DateTimeOffset(2026, month + 1, 3 + i * 7, 10, 0, 0, TimeSpan.FromHours(3)).ToUniversalTime();
                    var anon = n % 2 == 0 || !people.ContainsKey("u13");
                    await AddCase(historyKeys[n], historyHashes[n], category, doc, anon, anon ? null : people["u13"], opened, n % 5 < 2 ? CaseStatus.ClosedSub : CaseStatus.ClosedUnsub,
                        Severity.All[n % 3], "Historic report (seed data).", null);
                }
            return true;
        }, ct);

        // CASE-nnnn continues after the seed.
        await scope.AsSystemAsync(c => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO vio.code_counter (tenant_id, last_value) VALUES (kernel.current_tenant(), {0}) ON CONFLICT (tenant_id) DO UPDATE SET last_value = EXCLUDED.last_value",
            [Cases.Length + History.Sum()], c), ct);
        log.LogInformation("Speak-up demo keys (dev only): {Keys}", string.Join(", ", Cases.Select(m => m.Key)));
    }
}
