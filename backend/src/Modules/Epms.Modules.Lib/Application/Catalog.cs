using Epms.Modules.Adm.Contracts;
using Epms.Modules.Lib.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Lib.Application;

public sealed record TypeRef(string Code, string NameEn, string NameAr, string Icon);
public sealed record DepartmentRef(string Code, string NameEn, string NameAr);
public sealed record FrameworkRef(string Id, string Code, string NameEn, string NameAr);
public sealed record ClassificationRef(string Key, string LabelEn, string LabelAr);
public sealed record LibCatalog(IReadOnlyList<TypeRef> Types, IReadOnlyList<CategoryRef> Categories, IReadOnlyList<DepartmentRef> Departments,
    IReadOnlyList<ClassificationRef> Classifications, IReadOnlyList<FrameworkRef> Frameworks, IReadOnlyList<PersonRef> Owners, LibAbilities Abilities);
public sealed record LibAbilities(bool ViewDrafts, bool Edit, bool Import, bool PublishRetire);

/// <summary>Lookup lists for filters and forms in one call (types, categories, departments, frameworks, owners of visible documents).</summary>
internal sealed class CatalogService(ITaxonomy taxonomy, IDocumentTypeCatalogue types, IOrgDirectory org, DocumentService documents,
    Kernel.Security.IPermissionService permissions, Iam.Contracts.IUserDirectory users)
{
    /// <summary>Framework names until M15 owns them (ids match the seed's framework_ids).</summary>
    public static readonly FrameworkRef[] Frameworks =
    [
        new("f1", "CSCF", "Cybersecurity Controls Framework", "إطار ضوابط الأمن السيبراني"),
        new("f2", "PDP", "Personal Data Protection", "حماية البيانات الشخصية"),
        new("f3", "ITC", "IT Controls", "ضوابط تقنية المعلومات"),
        new("f4", "QMS", "Quality Management System", "نظام إدارة الجودة"),
    ];

    public async Task<LibCatalog> GetAsync(CancellationToken ct)
    {
        var t = (await types.ListAsync(false, ct)).Where(x => x.Active).Select(x => new TypeRef(x.Code, x.NameEn, x.NameAr, x.Icon)).ToList();
        var c = (await taxonomy.CategoriesAsync(ct)).Where(x => x.Active).Select(x => new CategoryRef(x.Id, x.Key, x.NameEn, x.NameAr, x.Icon, x.Tone)).ToList();
        var d = (await org.UnitsAsync(ct)).Where(x => x.Active).OrderBy(x => x.NameEn).Select(x => new DepartmentRef(x.Code, x.NameEn, x.NameAr)).ToList();
        var cls = (await taxonomy.ClassificationsAsync(ct)).Select(x => new ClassificationRef(x.Key, x.LabelEn, x.LabelAr)).ToList();
        IReadOnlyList<PersonRef> owners = [];
        if (permissions.Has(LibPermissions.ViewPublished) || permissions.Has(LibPermissions.ViewDrafts))
        {
            var ids = await documents.VisibleOwnerIdsAsync(ct);
            owners = (await users.GetManyAsync(ids, ct)).OrderBy(u => u.NameEn)
                .Select(u => new PersonRef(u.Id, u.NameEn, u.NameAr, u.Initials, u.AvatarColor, u.Status == "active")).ToList();
        }
        return new LibCatalog(t, c, d, cls, Frameworks, owners, new LibAbilities(permissions.Has(LibPermissions.ViewDrafts), permissions.Has(LibPermissions.Edit),
            permissions.Has(LibPermissions.ConfigDocuments), permissions.Has(LibPermissions.PublishRetire)));
    }
}
