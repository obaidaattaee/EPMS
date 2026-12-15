using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Imports;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Iam.Domain;
using Epms.Modules.Iam.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Iam.Application;

/// <summary>
/// Import options for users (wizard step 4): default roles for every row, rules such as "department = FIN → manager",
/// and what to do with users that already exist ("update" or "skip").
/// </summary>
/// <param name="SendInvitations">New local accounts get the set-up e-mail (M01 §8: only when ticked).</param>
public sealed record UserImportOptions(IReadOnlyList<string>? DefaultRoles, IReadOnlyList<UserImportRule>? Rules, string? Existing,
    bool? SendInvitations = null);

/// <summary>When <see cref="Field"/> (department, job_title or employment_type) equals <see cref="Value"/>, grant <see cref="Roles"/>.</summary>
public sealed record UserImportRule(string Field, string Value, IReadOnlyList<string> Roles);

/// <summary>Bulk users importer (M01-US-05, SDC-24). Upserts by email; the kernel handles files, dry run and chunks.</summary>
public sealed class UserImporter(IamDbContext db, IUserProvisioning provisioning, IAuditWriter audit, IPermissionService permissions,
    ICurrentUser me, IamCache cache, TemplateData templates, ImportContext context, IUnitOfWork uow, IJobScheduler jobs, ITenantContext tenant)
    : IImporter, IImportAuthorizer
{
    private UserImportOptions Options => context.OptionsAs<UserImportOptions>() ?? new(null, null, null);
    private bool SkipExisting => string.Equals(Options.Existing, "skip", StringComparison.OrdinalIgnoreCase);

    public string Key => "iam.users";
    public string LabelEn => "Users";
    public string LabelAr => "المستخدمون";
    public string Permission => IamPermissions.UsersImport;

    public ImportSchema Schema => _schema ??= new(
    [
        new ImportField("email", "Email", "البريد الإلكتروني", true, ImportFieldType.Email, "sara.alqahtani@nour.example", 254),
        new ImportField("name_en", "Name (English)", "الاسم (إنجليزي)", true, ImportFieldType.Text, "Sara Al-Qahtani", 200),
        new ImportField("name_ar", "Name (Arabic)", "الاسم (عربي)", false, ImportFieldType.Text, "سارة القحطاني", 200),
        new ImportField("org_unit_code", "Department code", "رمز الإدارة", false, ImportFieldType.Text, "FIN", 50),
        new ImportField("org_unit_en", "Department (English)", "الإدارة (إنجليزي)", false, ImportFieldType.Text, "Finance", 200),
        new ImportField("org_unit_ar", "Department (Arabic)", "الإدارة (عربي)", false, ImportFieldType.Text, "المالية", 200),
        new ImportField("manager_email", "Manager email", "بريد المدير", false, ImportFieldType.Email, "khalid.alotaibi@nour.example", 254),
        new ImportField("job_title_en", "Job title (English)", "المسمى الوظيفي (إنجليزي)", false, ImportFieldType.Text, "Accountant", 200),
        new ImportField("job_title_ar", "Job title (Arabic)", "المسمى الوظيفي (عربي)", false, ImportFieldType.Text, "محاسبة", 200),
        new ImportField("employment_type", "Employment type", "نوع التوظيف", false, ImportFieldType.Text, Domain.EmploymentTypes.Employee, 20),
        new ImportField("roles", "Roles (keys, comma-separated)", "الأدوار (رموز مفصولة بفواصل)", false, ImportFieldType.Text, templates.BaselineTemplate, 500),
    ]);

    private ImportSchema? _schema;

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        var type = row.Get("employment_type");
        if (type is not null && !Domain.EmploymentTypes.All.Contains(type.ToLowerInvariant()))
            errors.Add(new RowError("employment_type", "invalid_employment_type", "Employment type must be employee, contractor or external.",
                "يجب أن يكون نوع التوظيف: موظف أو متعاقد أو خارجي."));
        if (row.Get("manager_email") is { } m && m.Equals(row.Get("email"), StringComparison.OrdinalIgnoreCase))
            errors.Add(new RowError("manager_email", "self_manager", "A user can't be their own manager.", "لا يمكن أن يكون المستخدم مديرًا لنفسه."));
        if (row.Get("roles") is { } roles && roles.Split(',').Any(r => r.Trim().Any(ch => !(char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-'))))
            errors.Add(new RowError("roles", "invalid_role_key", "Role keys may contain only letters, digits, - and _.", "رموز الأدوار تحتوي على حروف وأرقام و - و _ فقط."));
        return errors;
    }

    public string NaturalKey(ImportRow row) => row.Get("email")!.ToLowerInvariant();

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var existing = new Dictionary<string, User>();
        foreach (var batch in rows.Select(NaturalKey).Chunk(1000))
            foreach (var u in await db.Users.AsNoTracking().Where(u => batch.Contains(u.Email.ToLower())).ToListAsync(ct))
                existing[u.Email.ToLowerInvariant()] = u;
        var result = new Dictionary<string, RowOutcome>();
        foreach (var r in rows)
        {
            var key = NaturalKey(r);
            result[key] = !existing.TryGetValue(key, out var u) ? RowOutcome.Create
                : SkipExisting ? RowOutcome.Unchanged
                : u.NameEn == r.Get("name_en") && u.NameAr == r.Get("name_ar") && (r.Get("org_unit_code") ?? u.OrgUnitCode) == u.OrgUnitCode
                  && u.JobTitleEn == r.Get("job_title_en") && RowRoles(r).Count == 0 ? RowOutcome.Unchanged : RowOutcome.Update;
        }
        return result;
    }

    public async Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        var keys = RoleKeys(chunk);
        if (keys.Count > 0) await LoadRolesAsync(keys, ct); // unknown roles; who may grant them was checked at dry run and commit
        int created = 0, updated = 0, unchanged = 0;
        if (SkipExisting)
        {
            var emails = chunk.Select(NaturalKey).ToList();
            var known = (await db.Users.AsNoTracking().Where(u => emails.Contains(u.Email.ToLower())).Select(u => u.Email.ToLower()).ToListAsync(ct)).ToHashSet();
            unchanged = chunk.Count(r => known.Contains(NaturalKey(r)));
            chunk = chunk.Where(r => !known.Contains(NaturalKey(r))).ToList();
        }
        // Managers first, so a report's manager_email resolves within the same chunk.
        var ordered = chunk.OrderBy(r => chunk.Any(o => o.Get("manager_email")?.Equals(r.Get("email"), StringComparison.OrdinalIgnoreCase) == true) ? 0 : 1);
        foreach (var r in ordered)
        {
            var res = await provisioning.UpsertAsync(new ProvisionedUser(r.Get("email")!, r.Get("name_en")!, r.Get("name_ar"), null,
                r.Get("org_unit_code"), r.Get("org_unit_en"), r.Get("org_unit_ar"), r.Get("manager_email"), r.Get("job_title_en"),
                r.Get("job_title_ar"), r.Get("employment_type")?.ToLowerInvariant() ?? Domain.EmploymentTypes.Employee, AuthSource.Local,
                RowRoles(r) is { Count: > 0 } roles ? roles : null), ct);
            if (res.Created) created++; else if (res.Changed) updated++; else unchanged++;
            await db.SaveChangesAsync(ct);
            if (res.Created && Options.SendInvitations == true)
            {
                var (tenantId, userId) = (tenant.TenantId, res.UserId);
                uow.AfterCommit(() => jobs.EnqueueForTenant<InvitationJob>(tenantId, $"iam:invite:{userId}", new InvitationJob.Args(userId)));
            }
        }
        audit.Record("iam.user.imported", "iam.user", "bulk", after: new { created, updated, unchanged });
        await cache.BumpAsync(ct);
        return new ImportApplyResult(created, updated, unchanged);
    }

    /// <summary>Runs in the importing user's request (dry run, commit): they may only grant roles they could assign by hand.</summary>
    public async Task AuthorizeAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var keys = RoleKeys(rows);
        if (keys.Count == 0) return;
        var roles = await LoadRolesAsync(keys, ct);
        if (permissions.Has(IamPermissions.RolesManage)) return;
        if (roles.Any(r => !PermissionMath.Covers(me.Permissions, r.Permissions.ToDictionary(p => p.PermissionKey, p => p.Scope))))
            throw new EpmsProblemException(403, "role_not_grantable");
    }

    private List<string> RoleKeys(IEnumerable<ImportRow> rows) => rows.SelectMany(RowRoles).Distinct().ToList();

    /// <summary>The row's own roles, plus the default roles and every matching assignment rule.</summary>
    internal List<string> RowRoles(ImportRow r)
    {
        var o = Options;
        var keys = new List<string>((r.Get("roles") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        keys.AddRange(o.DefaultRoles ?? []);
        foreach (var rule in o.Rules ?? [])
        {
            string?[] values = rule.Field switch
            {
                "department" => [r.Get("org_unit_code"), r.Get("org_unit_en"), r.Get("org_unit_ar")],
                "job_title" => [r.Get("job_title_en"), r.Get("job_title_ar")],
                "employment_type" => [r.Get("employment_type") ?? Domain.EmploymentTypes.Employee],
                _ => [],
            };
            if (values.Any(v => v is not null && v.Equals(rule.Value.Trim(), StringComparison.OrdinalIgnoreCase))) keys.AddRange(rule.Roles);
        }
        return keys.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct().ToList();
    }

    private async Task<List<Domain.Role>> LoadRolesAsync(IReadOnlyList<string> keys, CancellationToken ct)
    {
        var roles = await db.Roles.AsNoTracking().Include(r => r.Permissions).Where(r => keys.Contains(r.Key)).ToListAsync(ct);
        var unknown = keys.Except(roles.Select(r => r.Key)).ToList();
        if (unknown.Count > 0) throw new ValidationFailedException(new Dictionary<string, string[]> { ["roles"] = [.. unknown] });
        return roles;
    }
}
