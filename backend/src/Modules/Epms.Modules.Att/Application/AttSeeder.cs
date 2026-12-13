using System.Text.Json;
using Epms.Kernel.Data;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Att.Domain;
using Epms.Modules.Att.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;

namespace Epms.Modules.Att.Application;

/// <summary>
/// Seed (M10 §11), Nour tenant only and idempotent. Dates are relative to the tenant's today so the demo always reads the same:
/// - statement templates per document type (EN/AR);
/// - POL-IT-0012 (in force, read proof scroll + 3 min): a request for everyone, due two days ago, about two thirds acknowledged; in "Security Awareness Q4";
/// - Sara Al-Qahtani: 5 pending (POL-IT-0012 overdue, POL-HR-0003 in progress, POL-LG-0004, POL-PR-0002, STD-IS-0004) and 7 acknowledged (58%);
/// - campaigns "Annual Code of Conduct 2026" (≈50%), "Security Awareness Q4", rolling "New Joiner Essentials", completed "Data Privacy Refresh",
///   with request rows behind every funnel, daily and department figure.
/// </summary>
internal static class AttSeeder
{
    public const string SaraEmail = "sara.alqahtani@nour.example";

    private sealed record SeedRow(Guid UserId, Guid DocumentId, Guid VersionId, string Label, Guid? PublicationId, Guid? CampaignId, string Status,
        DateTimeOffset AssignedAt, DateTimeOffset DueAt, string Source, DateTimeOffset? OpenedAt, DateTimeOffset? ReadAt, DateTimeOffset? CompletedAt,
        string? Language, int? Quiz, string? Text, string? Hash);

    public static async Task SeedAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        if (tenant.Slug != "nour") return;
        var db = sp.GetRequiredService<AttDbContext>();
        if (await db.Attestations.AnyAsync(ct)) return;
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var users = sp.GetRequiredService<IUserDirectory>();
        var docs = sp.GetRequiredService<IDocumentCatalogue>();
        var versions = sp.GetRequiredService<IVersionQueries>();
        var publications = sp.GetRequiredService<IPublicationReader>();
        var audience = sp.GetRequiredService<IAudienceResolver>();
        var calendar = sp.GetRequiredService<ITenantCalendar>();
        var clock = sp.GetRequiredService<IClock>();
        await calendar.GetAsync(ct);
        var tz = calendar.TimeZone;
        var today = calendar.Today;
        var now = clock.UtcNow;
        DateTimeOffset At(int dayOffset, int hour = 10) => AttDates.EndOfDay(today.AddDays(dayOffset), tz).AddHours(hour - 24).AddSeconds(1);
        DateTimeOffset Due(int dayOffset) => AttDates.EndOfDay(today.AddDays(dayOffset), tz);

        var sara = (await users.FindAsync(SaraEmail, 1, ct)).FirstOrDefault(u => u.Email == SaraEmail);
        var reem = (await users.FindAsync("reem.aldosari@nour.example", 1, ct)).FirstOrDefault()?.Id;
        var everyoneLines = new List<AudienceLine> { new("include", AudienceAttributes.All, []) };
        var everyone = (await audience.MembersAsync(everyoneLines, "internal", ct)).OrderBy(x => x).ToList();
        if (sara is null || everyone.Count == 0) return;

        // Statement templates (tenant-editable; the panel and evidence use them).
        var statements = new[]
        {
            ("POL", AttStatement.DefaultEn, AttStatement.DefaultAr),
            ("STD", "I confirm that I have read and understood the {title} (version {version}) and will apply it in my work.",
                "أقر بأنني قرأت {title} (الإصدار {version}) وفهمته، وسأطبّقه في عملي."),
            ("PRC", "I confirm that I have read the {title} (version {version}) and will follow it.", "أقر بأنني قرأت {title} (الإصدار {version}) وسألتزم باتباعه."),
        };

        var info = new Dictionary<string, (DocumentInfo Doc, DocumentVersionInfo Version, PublicationInfo? Pub)>();
        foreach (var code in new[] { "POL-IT-0012", "POL-HR-0003", "POL-LG-0004", "POL-LG-0006", "POL-HR-0010", "POL-PR-0002", "STD-IS-0004", "POL-IS-0001",
                     "POL-HS-0001", "POL-FN-0005", "POL-FN-0009", "POL-RK-0001", "STD-PR-0002" })
        {
            var d = await docs.GetByCodeAsync(code, ct);
            var v = d is null ? null : await versions.GetPublishedAsync(d.Id, ct);
            if (d is null || v is null) continue;
            info[code] = (d, v, await publications.CurrentAsync(d.Id, null, ct));
        }
        if (!info.ContainsKey("POL-IT-0012")) return;

        var texts = new Dictionary<(string, string), (string Text, string Hash)>();
        (string Text, string Hash) Statement(string code, string lang)
        {
            if (texts.TryGetValue((code, lang), out var t)) return t;
            var (d, v, _) = info[code];
            var tpl = statements.FirstOrDefault(s => s.Item1 == d.TypeCode);
            var raw = lang == "ar" ? tpl.Item3 ?? AttStatement.DefaultAr : tpl.Item2 ?? AttStatement.DefaultEn;
            var text = AttStatement.Render(raw, d.Title(lang), v.DisplayLabel);
            return texts[(code, lang)] = (text, AttStatement.Hash(text));
        }

        var rows = new List<SeedRow>();
        var taken = new HashSet<(Guid, Guid)>(); // (user, version) pairs that already have a row
        var arabicSpeakers = everyone.Where((_, i) => i % 3 == 0).ToHashSet();
        string Lang(Guid u) => arabicSpeakers.Contains(u) ? "ar" : "en";
        static double Roll(Guid u, int salt) => (uint)HashCode.Combine(u, salt) % 10_000 / 10_000.0;
        // Departments differ (the by-department bars of the demo): a stable factor per org unit between 0.7 and 1.25.
        var unitOf = new Dictionary<Guid, string?>();
        foreach (var chunk in everyone.Chunk(2000))
            foreach (var p in await users.PeopleAsync(chunk, ct)) unitOf[p.Id] = p.OrgUnitCode;
        double Factor(Guid u) => unitOf.GetValueOrDefault(u) is { } code ? 0.7 + (code.Aggregate(17, (h, ch) => h * 31 + ch) & 0x7fffffff) % 56 / 100.0 : 1;

        void Add(string code, Guid user, Guid? campaign, string source, int assignedDay, int dueDay, double pOpen, double pRead, double pAck, int salt,
            int? quiz = null, bool forceOpen = false)
        {
            if (!info.TryGetValue(code, out var x) || (user == sara.Id && !forceOpen) || !taken.Add((user, x.Version.Id))) return;
            var r = Roll(user, salt) / (user == sara.Id ? 1 : Factor(user));
            var assigned = At(assignedDay, 9);
            var due = Due(dueDay);
            var range = Math.Max(1, Math.Min(0, dueDay) - assignedDay);
            var ack = !forceOpen && r < pAck;
            var read = ack || (!forceOpen && r < pRead);
            var opened = read || r < pOpen;
            var doneDay = Math.Min(0, assignedDay + (int)(Roll(user, salt + 7) * range));
            var completed = ack ? At(doneDay, 9 + (int)(Roll(user, salt + 3) * 8)) : (DateTimeOffset?)null;
            var openedAt = opened ? (completed?.AddMinutes(-12) ?? At(doneDay, 11)) : (DateTimeOffset?)null;
            var status = ack ? AttStatuses.Completed : due < now ? AttStatuses.Overdue : opened ? AttStatuses.InProgress : AttStatuses.Assigned;
            var lang = ack ? Lang(user) : null;
            var st = ack ? Statement(code, lang!) : default;
            rows.Add(new SeedRow(user, x.Doc.Id, x.Version.Id, x.Version.DisplayLabel, x.Pub?.Id, campaign, status, assigned, due, source, openedAt,
                read ? openedAt?.AddMinutes(5) : null, completed, lang, ack ? quiz : null, st.Text, st.Hash));
        }

        var cp1 = Guid.CreateVersion7(); var cp2 = Guid.CreateVersion7(); var cp3 = Guid.CreateVersion7(); var cp4 = Guid.CreateVersion7();
        var campaigns = new List<Campaign>
        {
            new() { Id = cp1, NameEn = "Annual Code of Conduct 2026", NameAr = "الإقرار السنوي بمدونة السلوك 2026", Kind = CampaignKinds.Fixed, StartsOn = today.AddDays(-18),
                DueOn = today.AddDays(12), AudienceCount = everyone.Count },
            new() { Id = cp2, NameEn = "Security Awareness Q4", NameAr = "التوعية الأمنية - الربع الرابع", Kind = CampaignKinds.Fixed, StartsOn = today.AddDays(-8),
                DueOn = today.AddDays(28), AudienceCount = everyone.Count },
            new() { Id = cp3, NameEn = "New Joiner Essentials", NameAr = "أساسيات الموظفين الجدد", Kind = CampaignKinds.Rolling, StartsOn = today.AddDays(-340), RollingDays = 14 },
            new() { Id = cp4, NameEn = "Data Privacy Refresh", NameAr = "تحديث خصوصية البيانات", Kind = CampaignKinds.Fixed, StartsOn = today.AddDays(-200),
                DueOn = today.AddDays(-165), AudienceCount = everyone.Count, Status = CampaignStatuses.Completed },
        };
        var items = new Dictionary<Guid, string[]>
        {
            [cp1] = ["POL-HR-0003", "POL-LG-0004", "POL-LG-0006", "POL-HR-0010"],
            [cp2] = ["POL-IT-0012", "POL-IS-0001", "STD-IS-0004"],
            [cp3] = ["POL-HR-0003", "POL-IT-0012", "POL-HS-0001", "POL-PR-0002"],
            [cp4] = ["POL-PR-0002", "STD-PR-0002"],
        };

        // Sara first, so her rows win over the bulk patterns.
        var s = sara.Id;
        Add("POL-IT-0012", s, cp2, AttSources.Publication, -23, -2, 1, 0, 0, 1, forceOpen: true);
        Add("POL-HR-0003", s, cp1, AttSources.Campaign, -18, 3, 1, 0, 0, 2, forceOpen: true);
        Add("POL-LG-0004", s, cp1, AttSources.Campaign, -18, 7, 0, 0, 0, 3, forceOpen: true);
        Add("POL-PR-0002", s, null, AttSources.Publication, -3, 11, 0, 0, 0, 4, forceOpen: true);
        Add("STD-IS-0004", s, cp2, AttSources.Publication, -8, 14, 0, 0, 0, 5, forceOpen: true);
        var history = new (string Code, string Lang, int Day, int? Quiz)[]
        {
            ("POL-FN-0005", "en", -307, 90), ("POL-IS-0001", "ar", -276, 100), ("POL-HS-0001", "en", -131, null), ("POL-HR-0010", "ar", -287, 80),
            ("POL-FN-0009", "en", -335, null), ("POL-RK-0001", "en", -325, 85), ("STD-PR-0002", "en", -84, 100),
        };
        foreach (var h in history)
        {
            if (!info.TryGetValue(h.Code, out var x) || !taken.Add((s, x.Version.Id))) continue;
            var st = Statement(h.Code, h.Lang);
            var done = At(h.Day, 10);
            rows.Add(new SeedRow(s, x.Doc.Id, x.Version.Id, x.Version.DisplayLabel, x.Pub?.Id, null, AttStatuses.Completed, done.AddDays(-6), Due(h.Day + 8),
                AttSources.Publication, done.AddMinutes(-15), done.AddMinutes(-4), done, h.Lang, h.Quiz, st.Text, st.Hash));
        }

        // POL-IT-0012 for everyone (publication rows, part of Security Awareness Q4): due two days ago, about two thirds done.
        foreach (var u in everyone) Add("POL-IT-0012", u, cp2, AttSources.Publication, -23, -2, 0.82, 0.74, 0.66, 11, quiz: null);
        // Annual Code of Conduct: four documents for everyone, ≈50% acknowledged.
        foreach (var u in everyone)
            foreach (var (code, i) in items[cp1].Select((c, i) => (c, i)))
                Add(code, u, cp1, AttSources.Campaign, -18, 12, 0.86, 0.73, 0.5 + (i - 1.5) * 0.04, 20 + i, quiz: i == 0 ? 90 : null);
        // Security Awareness Q4: the two other documents, ≈30% acknowledged.
        foreach (var u in everyone)
        {
            Add("POL-IS-0001", u, cp2, AttSources.Campaign, -8, 28, 0.45, 0.3, 0.17, 31, quiz: 85);
            Add("STD-IS-0004", u, cp2, AttSources.Campaign, -8, 28, 0.42, 0.28, 0.16, 32);
        }
        // Data Privacy Refresh (completed): nearly everyone acknowledged months ago.
        foreach (var u in everyone)
        {
            Add("STD-PR-0002", u, cp4, AttSources.Campaign, -200, -165, 0.99, 0.97, 0.955, 41);
            Add("POL-PR-0002", u, cp4, AttSources.Campaign, -200, -165, 0.99, 0.98, 0.96, 42);
        }
        // New Joiner Essentials (rolling): recent joiners, mostly done.
        foreach (var u in everyone.Where((_, i) => i % 40 == 7).Take(64))
            Add("POL-HS-0001", u, cp3, AttSources.Joiner, -20, -6, 0.97, 0.92, 0.86, 51);

        await uow.ExecuteAsync(async c =>
        {
            foreach (var (type, en, ar) in statements) db.Statements.Add(new StatementTemplate { TypeCode = type, TextEn = en, TextAr = ar });
            foreach (var cp in campaigns)
            {
                cp.Audience = JsonSerializer.Serialize(everyoneLines, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                cp.CreatedBy = reem; cp.CreatedAt = At((cp.StartsOn.DayNumber - today.DayNumber), 9);
                if (cp.Kind == CampaignKinds.Rolling) cp.AudienceCount = rows.Where(r => r.CampaignId == cp.Id).Select(r => r.UserId).Distinct().Count();
                db.Campaigns.Add(cp);
                foreach (var code in items[cp.Id].Where(info.ContainsKey)) db.CampaignItems.Add(new CampaignItem { CampaignId = cp.Id, DocumentId = info[code].Doc.Id });
            }
            await db.SaveChangesAsync(c);
            await InsertAsync(db, tenant.Id, rows, c);
            // Sara's POL-HR-0003 is in progress: 64% read, 1:10 of reading time.
            var hr = rows.First(r => r.UserId == s && r.DocumentId == info["POL-HR-0003"].Doc.Id);
            var id = await db.Attestations.Where(a => a.UserId == s && a.VersionId == hr.VersionId).Select(a => a.Id).FirstAsync(c);
            db.Progress.Add(new ReadProgress { AttestationId = id, MaxScrollPct = 64, ActiveSeconds = 70, LastHeartbeatAt = now.AddDays(-1) });
            await db.SaveChangesAsync(c);
        }, ct);

        // History: the reminders and escalations whose day has passed were sent back then, so the first hourly sweep after seeding sends only
        // what is due today instead of thousands of catch-up messages. Past-due open requests are overdue, with their escalation level.
        var rules = await sp.GetRequiredService<IReminderPolicy>().GetAsync(ReminderKinds.Attestation, ct);
        var steps = rules.Steps.Select(x => new AttSchedule.Step(x.OffsetDays, x.Action, x.Target)).ToList();
        var open = await db.Attestations.AsNoTracking().Where(a => AttStatuses.Open.Contains(a.Status)).Select(a => new { a.Id, a.DueAt }).ToListAsync(ct);
        var logs = new List<(Guid Id, string Kind, int Seq, DateTimeOffset At)>();
        var levels = new Dictionary<Guid, int>();
        foreach (var a in open)
            foreach (var m in AttSchedule.Milestones(AttDates.LocalDay(a.DueAt, tz), steps, rules.RepeatEveryDays, calendar.IsWorkingDay).Where(m => m.SendOn < today))
            {
                logs.Add((a.Id, m.Kind, m.Seq, AttDates.EndOfDay(m.SendOn, tz).AddHours(-15)));
                var level = m.Kind == ReminderKindsAtt.EscManager ? 1 : m.Kind == ReminderKindsAtt.EscHead ? 2 : 0;
                if (level > levels.GetValueOrDefault(a.Id)) levels[a.Id] = level;
            }
        await uow.ExecuteAsync(async c =>
        {
            await db.Attestations.Where(a => (a.Status == AttStatuses.Assigned || a.Status == AttStatuses.InProgress) && a.DueAt < now)
                .ExecuteUpdateAsync(x => x.SetProperty(a => a.Status, AttStatuses.Overdue), c);
            foreach (var lvl in new[] { 1, 2 })
            {
                var ids = levels.Where(kv => kv.Value == lvl).Select(kv => kv.Key).ToList();
                foreach (var chunk in ids.Chunk(5000))
                {
                    var list = chunk.ToList();
                    await db.Attestations.Where(a => list.Contains(a.Id)).ExecuteUpdateAsync(x => x.SetProperty(a => a.EscalationLevel, lvl), c);
                }
            }
            foreach (var batch in logs.Chunk(5000))
            {
                var conn = (NpgsqlConnection)db.Database.GetDbConnection();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "INSERT INTO att.reminder_log (tenant_id, attestation_id, kind, seq, sent_at) SELECT @t, x.a, x.k, x.s, x.at FROM unnest(@a, @k, @s, @at) AS x(a, k, s, at)";
                cmd.Parameters.Add(new NpgsqlParameter("t", tenant.Id));
                cmd.Parameters.Add(new NpgsqlParameter("a", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = batch.Select(x => x.Id).ToArray() });
                cmd.Parameters.Add(new NpgsqlParameter("k", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = batch.Select(x => x.Kind).ToArray() });
                cmd.Parameters.Add(new NpgsqlParameter("s", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = batch.Select(x => x.Seq).ToArray() });
                cmd.Parameters.Add(new NpgsqlParameter("at", NpgsqlDbType.Array | NpgsqlDbType.TimestampTz) { Value = batch.Select(x => x.At.UtcDateTime).ToArray() });
                await cmd.ExecuteNonQueryAsync(c);
            }
        }, ct);
    }

    private static async Task InsertAsync(AttDbContext db, Guid tenantId, IReadOnlyList<SeedRow> rows, CancellationToken ct)
    {
        foreach (var batch in rows.Chunk(2000))
        {
            var conn = (NpgsqlConnection)db.Database.GetDbConnection();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                INSERT INTO att.attestation (id, tenant_id, user_id, document_id, version_id, version_label, publication_id, campaign_id, status, assigned_at, due_at,
                    source, opened_at, read_proof_met_at, completed_at, late, language, quiz_score, statement_text, statement_hash, retain_until, ip, user_agent)
                SELECT gen_random_uuid(), @t, x.u, x.d, x.v, x.l, x.p, x.c, x.s, x.a, x.due, x.src, x.o, x.r, x.done, coalesce(x.done > x.due, false), x.lang, x.q, x.txt, x.h,
                    CASE WHEN x.done IS NULL THEN NULL ELSE (x.done + interval '7 years')::date END,
                    CASE WHEN x.done IS NULL THEN NULL ELSE '10.20.0.0'::inet + (abs(hashtext(x.u::text)) % 60000) END,
                    CASE WHEN x.done IS NULL THEN NULL ELSE 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36' END
                FROM unnest(@u, @d, @v, @l, @p, @c, @s, @a, @due, @src, @o, @r, @done, @lang, @q, @txt, @h)
                    AS x(u, d, v, l, p, c, s, a, due, src, o, r, done, lang, q, txt, h)
                """;
            void P<T>(string name, NpgsqlDbType type, IEnumerable<T> values) =>
                cmd.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Array | type) { Value = values.ToArray() });
            cmd.Parameters.Add(new NpgsqlParameter("t", tenantId));
            P("u", NpgsqlDbType.Uuid, batch.Select(r => r.UserId));
            P("d", NpgsqlDbType.Uuid, batch.Select(r => r.DocumentId));
            P("v", NpgsqlDbType.Uuid, batch.Select(r => r.VersionId));
            P("l", NpgsqlDbType.Text, batch.Select(r => r.Label));
            P("p", NpgsqlDbType.Uuid, batch.Select(r => r.PublicationId));
            P("c", NpgsqlDbType.Uuid, batch.Select(r => r.CampaignId));
            P("s", NpgsqlDbType.Text, batch.Select(r => r.Status));
            P("a", NpgsqlDbType.TimestampTz, batch.Select(r => r.AssignedAt.UtcDateTime));
            P("due", NpgsqlDbType.TimestampTz, batch.Select(r => r.DueAt.UtcDateTime));
            P("src", NpgsqlDbType.Text, batch.Select(r => r.Source));
            P("o", NpgsqlDbType.TimestampTz, batch.Select(r => r.OpenedAt?.UtcDateTime));
            P("r", NpgsqlDbType.TimestampTz, batch.Select(r => r.ReadAt?.UtcDateTime));
            P("done", NpgsqlDbType.TimestampTz, batch.Select(r => r.CompletedAt?.UtcDateTime));
            P("lang", NpgsqlDbType.Text, batch.Select(r => r.Language));
            P("q", NpgsqlDbType.Integer, batch.Select(r => r.Quiz));
            P("txt", NpgsqlDbType.Text, batch.Select(r => r.Text));
            P("h", NpgsqlDbType.Text, batch.Select(r => r.Hash));
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }
}
