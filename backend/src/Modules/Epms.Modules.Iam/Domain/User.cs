using Epms.Kernel.Data;

namespace Epms.Modules.Iam.Domain;

public static class UserStatus
{
    public const string Invited = "invited", Active = "active", Suspended = "suspended", Deactivated = "deactivated";
    public static readonly string[] All = [Invited, Active, Suspended, Deactivated];
}

public enum EmploymentKind { Employee, Contractor, Intern, External }

/// <summary>Employment type as stored (lower-case enum names). Not a role: roles live in iam.role (SDC-23).</summary>
public static class EmploymentTypes
{
    public static string Of(EmploymentKind kind) => kind.ToString().ToLowerInvariant();
    public static readonly string Employee = Of(EmploymentKind.Employee);
    public static readonly string Contractor = Of(EmploymentKind.Contractor);
    public static readonly string Intern = Of(EmploymentKind.Intern);
    public static readonly string External = Of(EmploymentKind.External);
    public static readonly string[] All = [Employee, Contractor, Intern, External];
}

public static class AuthSource
{
    public const string Sso = "sso", Scim = "scim", Hr = "hr", Local = "local";
    public static readonly string[] All = [Sso, Scim, Hr, Local];
    /// <summary>Name, email and department of these users come from the identity provider or HR.</summary>
    public static bool ManagedExternally(string source) => source is Sso or Scim or Hr;
}

/// <summary>A person in one tenant (SRS §6.2). Never hard-deleted: audit events reference it.</summary>
public sealed class User : ITenantOwned
{
    private User() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; set; }
    public string? Handle { get; private set; }
    public string? KeycloakSub { get; private set; }
    public string Email { get; private set; } = "";
    public string NameEn { get; private set; } = "";
    public string? NameAr { get; private set; }
    public byte[]? EmployeeNoEnc { get; private set; }
    public Guid? EmployeeNoKey { get; private set; }
    public Guid? OrgUnitId { get; private set; }
    public string? OrgUnitCode { get; private set; }
    public string? OrgUnitEn { get; private set; }
    public string? OrgUnitAr { get; private set; }
    public Guid? ManagerId { get; private set; }
    public string? JobTitleEn { get; private set; }
    public string? JobTitleAr { get; private set; }
    public Guid? LocationId { get; private set; }
    public string EmploymentType { get; private set; } = EmploymentTypes.Employee;
    public string Status { get; private set; } = UserStatus.Invited;
    public string PreferredLanguage { get; private set; } = "en";
    public string CalendarPref { get; private set; } = "both";
    public string ThemePref { get; private set; } = "system";
    public string AuthSource { get; private set; } = Domain.AuthSource.Sso;
    public bool MfaEnrolled { get; private set; }
    public DateTimeOffset? LastActiveAt { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? DeactivatedAt { get; private set; }
    public long Version { get; private set; }

    public List<UserRole> Roles { get; private set; } = [];

    public bool IsExternal => EmploymentType == EmploymentTypes.External;
    public string DisplayName(string lang) => lang == "ar" && !string.IsNullOrWhiteSpace(NameAr) ? NameAr! : NameEn;

    public static User Create(string email, string nameEn, string? nameAr, string authSource, string status, string employmentType,
        DateTimeOffset now, string? handle = null) => new()
    {
        Id = Guid.CreateVersion7(),
        Handle = handle,
        Email = email.Trim(),
        NameEn = nameEn.Trim(),
        NameAr = string.IsNullOrWhiteSpace(nameAr) ? null : nameAr.Trim(),
        AuthSource = authSource,
        Status = status,
        EmploymentType = employmentType,
        Version = 1,
        CreatedAt = now,
        UpdatedAt = now,
        DeactivatedAt = status == UserStatus.Deactivated ? now : null,
    };

    public void SetOrgUnit(Guid? id, string? code, string? en, string? ar) => (OrgUnitId, OrgUnitCode, OrgUnitEn, OrgUnitAr) = (id, code, en, ar);
    public void SetLocation(Guid? id) => LocationId = id;
    public void SetJobTitle(string? en, string? ar) => (JobTitleEn, JobTitleAr) = (Blank(en), Blank(ar));
    public void SetManager(Guid? managerId) => ManagerId = managerId == Id ? null : managerId;
    public void SetEmployeeNo(byte[]? cipher, Guid? keyId) => (EmployeeNoEnc, EmployeeNoKey) = (cipher, keyId);
    public void LinkSubject(string sub) => KeycloakSub = sub;
    public void MarkMfa(bool enrolled) => MfaEnrolled = enrolled;
    public void Seen(DateTimeOffset at) => LastActiveAt = at;
    public void SetSeedTimes(DateTimeOffset? lastActive, DateTimeOffset? deactivatedAt) => (LastActiveAt, DeactivatedAt) = (lastActive, deactivatedAt ?? DeactivatedAt);

    /// <summary>Updates identity fields. Returns false when nothing changed.</summary>
    public bool UpdateProfile(string email, string nameEn, string? nameAr, DateTimeOffset now)
    {
        var (e, en, ar) = (email.Trim(), nameEn.Trim(), Blank(nameAr));
        if (e == Email && en == NameEn && ar == NameAr) return false;
        (Email, NameEn, NameAr) = (e, en, ar);
        Touch(now);
        return true;
    }

    public bool SetPreferences(string? language, string? calendar, string? theme, DateTimeOffset now)
    {
        var changed = false;
        if (language is not null && language != PreferredLanguage) { PreferredLanguage = language; changed = true; }
        if (calendar is not null && calendar != CalendarPref) { CalendarPref = calendar; changed = true; }
        if (theme is not null && theme != ThemePref) { ThemePref = theme; changed = true; }
        if (changed) Touch(now);
        return changed;
    }

    public void Activate(DateTimeOffset now) { if (Status != UserStatus.Active) { Status = UserStatus.Active; DeactivatedAt = null; Touch(now); } }
    public void Suspend(DateTimeOffset now) { if (Status != UserStatus.Suspended) { Status = UserStatus.Suspended; Touch(now); } }
    public void Deactivate(DateTimeOffset now) { if (Status != UserStatus.Deactivated) { Status = UserStatus.Deactivated; DeactivatedAt = now; Touch(now); } }

    public void Touch(DateTimeOffset now) { UpdatedAt = now; Version++; }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

public sealed class UserRole : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public Guid RoleId { get; set; }
    public string? GrantedBy { get; set; }
    public DateTimeOffset GrantedAt { get; set; }
    public string Source { get; set; } = "manual";
}
