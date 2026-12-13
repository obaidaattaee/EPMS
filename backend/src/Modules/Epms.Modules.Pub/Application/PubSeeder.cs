using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Pub.Domain;
using Epms.Modules.Pub.Infrastructure;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Pub.Application;

/// <summary>
/// Seed (M09 §11), Nour tenant only and idempotent:
/// - POL-IT-0012 v3.1 in force for everyone (dynamic, acknowledgment required);
/// - POL-IS-0001 and STD-IS-0004 for everyone plus the external contractor Omar Tanaka, so the Partner Portal lists exactly those two;
/// - STD-PR-0002 v1.4 (approved minor revision of the published v1.3) scheduled for 08:00 in seven days, for everyone.
/// PRC-IT-0014 v2.0 stays Approved, ready for the wizard. Other documents in force keep the provisional "applicable to me" rule (no publication).
/// </summary>
internal static class PubSeeder
{
    public const string ExternalEmail = "omar.tanaka.07@partner.example";

    public static async Task SeedAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        if (tenant.Slug != "nour") return;
        var db = sp.GetRequiredService<PubDbContext>();
        if (await db.Publications.AnyAsync(ct)) return;
        var users = sp.GetRequiredService<IUserDirectory>();
        var omar = (await users.FindAsync(ExternalEmail, 5, ct)).FirstOrDefault(u => u.Email == ExternalEmail);
        if (omar is null) return;
        var docs = sp.GetRequiredService<IDocumentCatalogue>();
        var versions = sp.GetRequiredService<IVersionQueries>();
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var publishing = sp.GetRequiredService<PublishingService>();
        var audience = sp.GetRequiredService<AudienceService>();
        var clock = sp.GetRequiredService<IClock>();
        var calendar = sp.GetRequiredService<ICalendar>();
        var now = clock.UtcNow;
        var reem = (await users.FindAsync("reem.aldosari@nour.example", 1, ct)).FirstOrDefault()?.Id;

        var everyone = new AudienceLine(AudienceEvaluator.Include, AudienceAttributes.All, []);
        var withOmar = new AudienceLine(AudienceEvaluator.Include, AudienceAttributes.User, [omar.Id.ToString()]);
        await InForceAsync("POL-IT-0012", [everyone], 21);
        await InForceAsync("POL-IS-0001", [everyone, withOmar], 14);
        await InForceAsync("STD-IS-0004", [everyone, withOmar], 14);
        // The documents of the seeded acknowledgment campaigns (M10): in force for everyone with the same read-proof, so Sara's pending items show progress.
        foreach (var code in new[] { "POL-HR-0003", "POL-LG-0004", "POL-LG-0006", "POL-HR-0010", "POL-PR-0002" }) await InForceAsync(code, [everyone], 14);

        async Task InForceAsync(string code, IReadOnlyList<AudienceLine> lines, int dueDays)
        {
            var d = await docs.GetByCodeAsync(code, ct);
            var v = d is null ? null : await versions.GetPublishedAsync(d.Id, ct);
            if (d is null || v is null) return;
            var members = (await audience.EvaluateAsync(lines, d.Classification, ct)).Members;
            await uow.ExecuteAsync(async c =>
            {
                var at = v.PublishedAt ?? now.AddDays(-30);
                var rule = new AudienceRuleRow { Id = Guid.CreateVersion7(), Rules = AudienceJson.Write(lines), Dynamic = true, CreatedBy = reem, CreatedAt = at };
                db.AudienceRules.Add(rule);
                var p = new Publication
                {
                    Id = Guid.CreateVersion7(), DocumentId = d.Id, VersionId = v.Id, VersionLabel = v.DisplayLabel, ChangeClass = v.ChangeClass ?? "major",
                    Languages = [.. d.Languages], Status = PublicationStatuses.Published, EffectiveAt = at, PublishedAt = at, PublishedBy = reem, RequestedBy = reem,
                    RequestedAt = at, AudienceRuleId = rule.Id, AudienceCountAtPublish = members.Count, AttestationRequired = d.AttestationRequired,
                    AttestationDueDays = dueDays, Frequency = AttestationFrequencies.EachMajor,
                    ReadProof = AudienceJson.Write(new ReadProof(true, 180, false)), MaterialisedCount = members.Count, NotifiedAt = at,
                    ExternalVisible = lines.Contains(withOmar),
                };
                db.Publications.Add(p);
                foreach (var lang in p.Languages)
                    db.PublicationLanguages.Add(new PublicationLanguage { PublicationId = p.Id, DocumentId = d.Id, Language = lang, Status = PublicationStatuses.Published });
                await db.SaveChangesAsync(c);
                await publishing.InsertMembersAsync(p.Id, members.ToList(), "initial", at, c);
                if (p.ExternalVisible) await sp.GetRequiredService<IDocumentLifecycle>().SetExternalAudienceAsync(d.Id, [omar.Id], c);
            }, ct);
        }

        // STD-PR-0002 v1.4: approved, scheduled for 08:00 tenant time in seven days, for everyone (like the version in force).
        var scheduledDoc = await docs.GetByCodeAsync("STD-PR-0002", ct);
        var approved = scheduledDoc is null ? null : (await versions.ListAsync(scheduledDoc.Id, ct)).FirstOrDefault(x => x.Status == "approved");
        if (scheduledDoc is not null && approved is not null)
        {
            var day = calendar.Today.AddDays(7).ToDateTime(new TimeOnly(8, 0), DateTimeKind.Unspecified);
            var effectiveAt = new DateTimeOffset(day, calendar.TimeZone.GetUtcOffset(day)).ToUniversalTime();
            var lines = new List<AudienceLine> { everyone };
            var count = (await audience.EvaluateAsync(lines, scheduledDoc.Classification, ct)).Members.Count;
            await uow.ExecuteAsync(async c =>
            {
                var rule = new AudienceRuleRow { Id = Guid.CreateVersion7(), Rules = AudienceJson.Write(lines), Dynamic = true, CreatedBy = reem, CreatedAt = now };
                db.AudienceRules.Add(rule);
                var p = new Publication
                {
                    Id = Guid.CreateVersion7(), DocumentId = scheduledDoc.Id, VersionId = approved.Id, VersionLabel = approved.DisplayLabel,
                    ChangeClass = approved.ChangeClass ?? "major", Languages = [.. scheduledDoc.Languages], Status = PublicationStatuses.Scheduled,
                    EffectiveAt = effectiveAt, RequestedBy = reem, RequestedAt = now, AudienceRuleId = rule.Id, AudienceCountAtPublish = count,
                    AttestationRequired = scheduledDoc.AttestationRequired, AttestationDueDays = 14, Frequency = AttestationFrequencies.EachMajor,
                    ReadProof = AudienceJson.Write(new ReadProof(true, null, false)),
                };
                db.Publications.Add(p);
                await db.SaveChangesAsync(c);
                var tenantId = tenant.Id;
                uow.AfterCommit(() => sp.GetRequiredService<IJobScheduler>().ScheduleForTenant<GoLiveJob>(tenantId, $"pub:{p.Id:N}:go", effectiveAt - now,
                    new GoLiveJob.Args(p.Id)));
            }, ct);
        }
    }
}
