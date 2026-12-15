using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Iam.Domain;
using Epms.Modules.Iam.Infrastructure;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Iam.Application;

public sealed record RoleDto(Guid Id, string Key, string NameEn, string NameAr, string? DescriptionEn, string? DescriptionAr,
    string? TemplateKey, bool IsTemplateBased, bool DiffersFromTemplate, Guid? ClonedFrom, int SortOrder, int UserCount,
    IReadOnlyDictionary<string, string> Permissions, long Version);
public sealed record RoleTemplateDto(string Key, string NameEn, string NameAr, string DescriptionEn, string DescriptionAr, int Version,
    IReadOnlyDictionary<string, string> Permissions);
public sealed record SaveRoleRequest(string NameEn, string NameAr, string? DescriptionEn, string? DescriptionAr,
    IReadOnlyDictionary<string, string>? Permissions, Guid? CloneFrom = null, string? CloneTemplate = null);
public sealed record RoleChangePreview(int UsersAffected, IReadOnlyList<GrantDiff> Changes);
public sealed record GrantDiff(string Permission, string? From, string? To);

public sealed class SaveRoleValidator : AbstractValidator<SaveRoleRequest>
{
    public SaveRoleValidator()
    {
        RuleFor(x => x.NameEn).NotEmpty().MaximumLength(80).Label("Name (English)", "الاسم بالإنجليزية");
        RuleFor(x => x.NameAr).NotEmpty().MaximumLength(80).Label("Name (Arabic)", "الاسم بالعربية");
        RuleFor(x => x.DescriptionEn).MaximumLength(300).Label("Description (English)", "الوصف بالإنجليزية");
        RuleFor(x => x.DescriptionAr).MaximumLength(300).Label("Description (Arabic)", "الوصف بالعربية");
    }
}

/// <summary>Tenant-editable roles (IAM-04). Templates are copied in as ordinary roles that can be reset.</summary>
public sealed class RoleHandlers(
    IamDbContext db, IUnitOfWork uow, IAuditWriter audit, IOutbox outbox, IPermissionService permissions, IClock clock,
    IamCache cache, TemplateData templates, IPermissionCatalogue catalogue)
{
    public async Task<IReadOnlyList<RoleDto>> ListAsync(CancellationToken ct)
    {
        permissions.Require(IamPermissions.RolesManage);
        var roles = await db.Roles.AsNoTracking().Include(r => r.Permissions).OrderBy(r => r.SortOrder).ThenBy(r => r.NameEn).ToListAsync(ct);
        var counts = await db.UserRoles.AsNoTracking()
            .Join(db.Users.AsNoTracking().Where(u => u.Status != UserStatus.Deactivated), ur => ur.UserId, u => u.Id, (ur, _) => ur.RoleId)
            .GroupBy(r => r).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        return roles.Select(r => ToDto(r, counts.GetValueOrDefault(r.Id))).ToList();
    }

    public async Task<RoleDto> GetAsync(Guid id, CancellationToken ct)
    {
        permissions.Require(IamPermissions.RolesManage);
        var r = await db.Roles.AsNoTracking().Include(x => x.Permissions).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException();
        return ToDto(r, await db.UserRoles.CountAsync(ur => ur.RoleId == id, ct));
    }

    public IReadOnlyList<RoleTemplateDto> Templates()
    {
        permissions.Require(IamPermissions.RolesManage);
        return templates.Templates.Select(t =>
        {
            var m = templates.Metas[t.Key];
            return new RoleTemplateDto(t.Key, m.NameEn, m.NameAr, m.DescriptionEn, m.DescriptionAr, templates.Version, t.Value);
        }).OrderBy(t => templates.Metas[t.Key].Order).ToList();
    }

    public async Task<RoleDto> CreateAsync(SaveRoleRequest req, CancellationToken ct)
    {
        permissions.Require(IamPermissions.RolesManage);
        await new SaveRoleValidator().ValidateAndThrowAsync(req, ct);
        IReadOnlyDictionary<string, string> grants = req.Permissions ?? new Dictionary<string, string>();
        if (req.Permissions is null && req.CloneFrom is { } src)
            grants = (await db.Roles.AsNoTracking().Include(r => r.Permissions).FirstOrDefaultAsync(r => r.Id == src, ct) ?? throw new NotFoundException()).Grants;
        else if (req.Permissions is null && req.CloneTemplate is { } tk)
            grants = templates.Templates.GetValueOrDefault(tk) ?? throw new NotFoundException();
        ValidateGrants(grants);
        var role = await uow.ExecuteAsync(async c =>
        {
            var key = await UniqueKeyAsync(Slug(req.NameEn), c);
            var r = Role.Create(key, req.NameEn, req.NameAr, req.DescriptionEn, req.DescriptionAr, grants, clock.UtcNow, clonedFrom: req.CloneFrom,
                sortOrder: 1000);
            db.Roles.Add(r);
            audit.Record("iam.role.created", "iam.role", r.Id.ToString(), after: new { r.Key, r.NameEn, r.NameAr, Permissions = grants, req.CloneFrom, req.CloneTemplate });
            return r;
        }, ct);
        return await GetAsync(role.Id, ct);
    }

    /// <summary>How many users a grant change affects, with the diff (shown before saving).</summary>
    public async Task<RoleChangePreview> PreviewAsync(Guid id, IReadOnlyDictionary<string, string> grants, CancellationToken ct)
    {
        permissions.Require(IamPermissions.RolesManage);
        var r = await db.Roles.AsNoTracking().Include(x => x.Permissions).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException();
        return new RoleChangePreview(await db.UserRoles.CountAsync(ur => ur.RoleId == id, ct), Diff(r.Grants, grants));
    }

    public async Task<RoleDto> UpdateAsync(Guid id, SaveRoleRequest req, CancellationToken ct)
    {
        permissions.Require(IamPermissions.RolesManage);
        await new SaveRoleValidator().ValidateAndThrowAsync(req, ct);
        if (req.Permissions is not null) ValidateGrants(req.Permissions);
        var changed = false;
        await uow.ExecuteAsync(async c =>
        {
            var r = await db.Roles.Include(x => x.Permissions).FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException();
            var before = new { r.NameEn, r.NameAr, Permissions = r.Grants };
            if (req.Permissions is not null &&
                !await EffectivePermissions.TenantKeepsAdminAsync(db, null, (rid, g) => rid == id ? new Dictionary<string, string>(req.Permissions) : g, null, c))
                throw new EpmsProblemException(409, "last_admin");
            changed |= r.Rename(req.NameEn, req.NameAr, req.DescriptionEn, req.DescriptionAr, clock.UtcNow);
            // An admin's grant save (or reset) is a decision about the current template: stamp the version so a later template upgrade
            // never re-adds a key they just removed (FS-M17-1 security review).
            if (req.Permissions is not null && r.TemplateKey is not null && r.TemplateVersion != templates.Version)
            {
                r.MarkTemplateVersion(templates.Version);
                changed = true;
            }
            if (req.Permissions is not null && r.SetGrants(req.Permissions, clock.UtcNow))
            {
                changed = true;
                outbox.Publish(new RolesChanged(await HoldersAsync(id, c), [id]));
            }
            if (changed) audit.Record("iam.role.updated", "iam.role", r.Id.ToString(), before, new { r.NameEn, r.NameAr, Permissions = r.Grants });
        }, ct);
        if (changed) await cache.BumpAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task<RoleDto> ResetToTemplateAsync(Guid id, CancellationToken ct)
    {
        permissions.Require(IamPermissions.RolesManage);
        var r = await db.Roles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException();
        if (r.TemplateKey is null || !templates.Templates.TryGetValue(r.TemplateKey, out var grants))
            throw new EpmsProblemException(409, "conflict");
        var m = templates.Metas[r.TemplateKey];
        return await UpdateAsync(id, new SaveRoleRequest(m.NameEn, m.NameAr, m.DescriptionEn, m.DescriptionAr, grants), ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        permissions.Require(IamPermissions.RolesManage);
        await uow.ExecuteAsync(async c =>
        {
            var r = await db.Roles.Include(x => x.Permissions).FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException();
            var holders = await db.UserRoles.CountAsync(ur => ur.RoleId == id, c);
            if (holders > 0) throw new EpmsProblemException(409, "role_in_use", detail: holders.ToString());
            db.Roles.Remove(r);
            audit.Record("iam.role.deleted", "iam.role", r.Id.ToString(), before: new { r.Key, r.NameEn, Permissions = r.Grants });
        }, ct);
        await cache.BumpAsync(ct);
    }

    private void ValidateGrants(IReadOnlyDictionary<string, string> grants)
    {
        foreach (var (key, scope) in grants)
        {
            if (catalogue.Find(key) is null) throw new EpmsProblemException(422, "unknown_permission", detail: key);
            if (!catalogue.Allows(key, scope)) throw new EpmsProblemException(422, "scope_not_allowed", detail: $"{key}:{scope}");
        }
    }

    private async Task<IReadOnlyList<Guid>> HoldersAsync(Guid roleId, CancellationToken ct) =>
        await db.UserRoles.Where(ur => ur.RoleId == roleId).Select(ur => ur.UserId).ToListAsync(ct);

    private async Task<string> UniqueKeyAsync(string baseKey, CancellationToken ct)
    {
        var key = baseKey;
        for (var i = 2; await db.Roles.AnyAsync(r => r.Key == key, ct); i++) key = $"{baseKey}-{i}";
        return key;
    }

    private static string Slug(string name)
    {
        var s = new string(name.ToLowerInvariant().Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '-').ToArray()).Trim('-');
        while (s.Contains("--")) s = s.Replace("--", "-");
        return "custom-" + (s.Length == 0 ? "role" : s[..Math.Min(40, s.Length)]);
    }

    internal static IReadOnlyList<GrantDiff> Diff(IReadOnlyDictionary<string, string> from, IReadOnlyDictionary<string, string> to) =>
        from.Keys.Union(to.Keys).OrderBy(k => k)
            .Select(k => new GrantDiff(k, from.GetValueOrDefault(k), to.GetValueOrDefault(k)))
            .Where(d => d.From != d.To).ToList();

    private RoleDto ToDto(Role r, int users)
    {
        var differs = r.TemplateKey is not null && templates.Templates.TryGetValue(r.TemplateKey, out var t) && Diff(t, r.Grants).Count > 0;
        return new RoleDto(r.Id, r.Key, r.NameEn, r.NameAr, r.DescriptionEn, r.DescriptionAr, r.TemplateKey, r.TemplateKey is not null, differs,
            r.ClonedFrom, r.SortOrder, users, r.Grants, r.Version);
    }
}
