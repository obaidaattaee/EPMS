using Epms.Kernel.Data;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Prt.Domain;
using Epms.Modules.Prt.Infrastructure;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Prt.Application;

/// <summary>
/// Seed (M12 §11), Nour tenant only and idempotent: Sara's open question to Noura on POL-IT-0012 §3.3, and Sara's question on POL-HR-0003 answered by
/// its owner. Sara's favourites (POL-IT-0012, POL-FN-0005) are seeded by M03.
/// </summary>
internal static class PrtSeeder
{
    public static async Task SeedAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        if (tenant.Slug != "nour") return;
        var db = sp.GetRequiredService<PrtDbContext>();
        if (await db.Questions.AnyAsync(ct)) return;
        var docs = sp.GetRequiredService<IDocumentCatalogue>();
        var versions = sp.GetRequiredService<IVersionQueries>();
        var clauses = sp.GetRequiredService<IClauseReader>();
        var users = sp.GetRequiredService<IUserDirectory>();
        var now = sp.GetRequiredService<IClock>().UtcNow;
        var sara = (await users.FindAsync("sara.alqahtani@nour.example", 1, ct)).FirstOrDefault()?.Id;
        if (sara is null) return;

        async Task<OwnerQuestion?> AskAsync(string code, Func<VersionClause, bool> pick, string body, DateTimeOffset at)
        {
            var d = await docs.GetByCodeAsync(code, ct);
            if (d is null || await versions.GetPublishedAsync(d.Id, ct) is not { } v) return null;
            var clause = (await clauses.GetClausesAsync(v.Id, d.MasterLanguage, ct)).FirstOrDefault(c => !c.Heading && pick(c));
            return new OwnerQuestion
            {
                Id = Guid.CreateVersion7(), TenantId = tenant.Id, DocumentId = d.Id, VersionId = v.Id, ClauseKey = clause?.StableKey, ClauseNumber = clause?.Number,
                AskerId = sara.Value, Body = body, Language = "en", CreatedAt = at,
            };
        }

        var list = new List<OwnerQuestion>();
        if (await AskAsync("POL-IT-0012", c => c.Number == "3.3", "Does clause 3.3 apply to encrypted USB drives issued by IT?", now.AddDays(-2)) is { } open)
            list.Add(open);
        if (await AskAsync("POL-HR-0003", _ => true, "Does this apply to gifts from a supplier during Ramadan, such as dates or a hamper?", now.AddDays(-9)) is { } hr
            && await docs.GetAsync(hr.DocumentId, ct) is { } hrDoc)
        {
            hr.Status = QuestionStatuses.Answered;
            hr.AnswerBody = "Yes. Seasonal gifts follow the same rule: anything above SAR 300 must be declared within 5 working days, and perishable gifts can be shared with the team.";
            hr.AnsweredBy = hrDoc.OwnerId;
            hr.AnsweredAt = now.AddDays(-8);
            list.Add(hr);
        }
        if (list.Count == 0) return;
        await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(async c =>
        {
            db.Questions.AddRange(list);
            await db.SaveChangesAsync(c);
        }, ct);
    }
}
