using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Epms.Modules.Int.Contracts;

namespace Epms.Modules.Int.Domain;

public sealed record GroupRoleRule(string Group, string RoleKey);
public sealed record GroupGroupRule(string Group, string GroupName);

/// <summary>Directory sync rules (§7.2b step 3).</summary>
public sealed record DirectoryRules(IReadOnlyList<GroupRoleRule> GroupRoles, IReadOnlyList<GroupGroupRule> GroupGroups, string? DefaultRoleKey,
    bool DeactivateOnRemoval, string? ScopeFilter)
{
    public static readonly DirectoryRules Empty = new([], [], null, false, null);

    /// <summary>Every role key the rules can grant (for the privilege-escalation check).</summary>
    public IEnumerable<string> RoleKeys => GroupRoles.Select(r => r.RoleKey).Append(DefaultRoleKey).OfType<string>().Where(k => k.Length > 0).Distinct();

    /// <summary>Group names/ids the rules refer to (connectors read their members).</summary>
    public IEnumerable<string> Groups => GroupRoles.Select(r => r.Group).Concat(GroupGroups.Select(g => g.Group)).Where(g => g.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);

    public static bool GroupMatches(string rule, string group) =>
        string.Equals(rule, group, StringComparison.OrdinalIgnoreCase)
        // LDAP DNs: "cn=finance-managers,ou=groups,…" matches the rule "finance-managers" or "cn=finance-managers".
        || group.StartsWith("cn=", StringComparison.OrdinalIgnoreCase) && group.Split(',')[0][3..].Equals(rule.StartsWith("cn=", StringComparison.OrdinalIgnoreCase) ? rule[3..] : rule, StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<string> RolesFor(DirectoryUser u) =>
        GroupRoles.Where(r => u.Groups.Any(g => GroupMatches(r.Group, g))).Select(r => r.RoleKey).Distinct().ToList();
}

public sealed record DirectorySchedule(string Mode, string? At)
{
    public static readonly DirectorySchedule Manual = new("manual", null);

    public bool IsValid => Mode switch
    {
        "manual" or "hourly" => true,
        "daily" => TimeOnly.TryParseExact(At, "HH:mm", out _),
        _ => false,
    };

    /// <summary>Due now (tenant local time) given the last sync.</summary>
    public bool IsDue(DateTime? lastLocal, DateTime nowLocal) => Mode switch
    {
        "hourly" => lastLocal is null || nowLocal - lastLocal.Value >= TimeSpan.FromMinutes(59),
        "daily" when TimeOnly.TryParseExact(At, "HH:mm", out var at) =>
            nowLocal.TimeOfDay >= at.ToTimeSpan() && (lastLocal is null || lastLocal.Value < nowLocal.Date + at.ToTimeSpan()),
        _ => false,
    };
}

/// <summary>A member last seen for a connector (the snapshot the planner compares against).</summary>
public sealed record KnownMember(string ExternalId, Guid? UserId, string Email, byte[] Hash, bool InScope);

public sealed record PlannedUser(DirectoryUser User, string Action, IReadOnlyList<string> RoleKeys, byte[] Hash);

/// <summary>What a sync would do: create / update / unchanged per user, and who leaves scope.</summary>
public sealed record DirectoryPlan(IReadOnlyList<PlannedUser> Users, IReadOnlyList<KnownMember> Removed)
{
    public int Creates => Users.Count(u => u.Action == "create");
    public int Updates => Users.Count(u => u.Action == "update");
}

/// <summary>
/// Pure planning shared by dry run and sync: compares what the directory returned with the members seen last time. In a full read every
/// in-scope member missing now has left scope; in a delta read only the ids the directory reports removed have.
/// </summary>
public static class DirectoryPlanner
{
    public static DirectoryPlan Plan(IReadOnlyCollection<KnownMember> known, IReadOnlyList<DirectoryUser> users, IReadOnlyCollection<string> removedIds,
        bool fullRead, DirectoryRules rules, Func<string, bool> emailExists)
    {
        var byId = known.ToDictionary(k => k.ExternalId, StringComparer.Ordinal);
        var planned = new List<PlannedUser>();
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var u in users.Where(u => u.Active))
        {
            present.Add(u.ExternalId);
            var roles = rules.RolesFor(u);
            var hash = Hash(u, roles);
            string action;
            if (byId.TryGetValue(u.ExternalId, out var k) && k.InScope) action = k.Hash.AsSpan().SequenceEqual(hash) ? "unchanged" : "update";
            else action = k?.UserId is not null || emailExists(u.Email) ? "update" : "create";
            planned.Add(new PlannedUser(u, action, roles, hash));
        }
        var inactive = users.Where(u => !u.Active).Select(u => u.ExternalId).ToHashSet(StringComparer.Ordinal);
        var removed = known.Where(k => k.InScope && !present.Contains(k.ExternalId)
                                       && (fullRead || removedIds.Contains(k.ExternalId) || inactive.Contains(k.ExternalId))).ToList();
        return new DirectoryPlan(planned, removed);
    }

    public static byte[] Hash(DirectoryUser u, IReadOnlyList<string> roles) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            u.Email, u.NameEn, u.NameAr, u.EmployeeNo, u.OrgUnitCode, u.JobTitleEn, u.ManagerEmail, u.EmploymentType,
            Groups = u.Groups.Order(StringComparer.OrdinalIgnoreCase).ToArray(), Roles = roles.Order(StringComparer.Ordinal).ToArray(),
        })));
}

/// <summary>EPMS attributes a directory maps onto, and each kind's default source attributes.</summary>
public static class DirectoryFields
{
    public const string Email = "email", NameEn = "nameEn", NameAr = "nameAr", EmployeeNo = "employeeNo", OrgUnitCode = "orgUnitCode",
        JobTitleEn = "jobTitleEn", ManagerEmail = "managerEmail", EmploymentType = "employmentType";

    public static readonly string[] All = [Email, NameEn, NameAr, EmployeeNo, OrgUnitCode, JobTitleEn, ManagerEmail, EmploymentType];

    public static IReadOnlyDictionary<string, string> Defaults(string kind) => kind switch
    {
        DirectoryKinds.Ldap => new Dictionary<string, string>
        {
            [Email] = "mail", [NameEn] = "cn", [EmployeeNo] = "employeeNumber", [OrgUnitCode] = "departmentNumber", [JobTitleEn] = "title",
        },
        DirectoryKinds.Entra => new Dictionary<string, string>
        {
            [Email] = "mail", [NameEn] = "displayName", [EmployeeNo] = "employeeId", [OrgUnitCode] = "department", [JobTitleEn] = "jobTitle",
        },
        DirectoryKinds.Okta => new Dictionary<string, string>
        {
            [Email] = "email", [NameEn] = "displayName", [EmployeeNo] = "employeeNumber", [OrgUnitCode] = "department", [JobTitleEn] = "title",
        },
        _ => new Dictionary<string, string>
        {
            [Email] = "primaryEmail", [NameEn] = "name.fullName", [EmployeeNo] = "externalIds.organization", [OrgUnitCode] = "orgUnitPath",
            [JobTitleEn] = "organizations.title",
        },
    };

    /// <summary>Builds a directory user from raw attributes with the mapping (falling back to the kind's defaults).</summary>
    public static DirectoryUser? Map(string kind, string externalId, IReadOnlyDictionary<string, string?> raw, IReadOnlyDictionary<string, string> mapping,
        bool active, IReadOnlyList<string> groups)
    {
        var defaults = Defaults(kind);
        string? Get(string field)
        {
            var attr = mapping.TryGetValue(field, out var m) && !string.IsNullOrWhiteSpace(m) ? m : defaults.GetValueOrDefault(field);
            if (attr is null) return null;
            var v = raw.FirstOrDefault(kv => kv.Key.Equals(attr, StringComparison.OrdinalIgnoreCase)).Value;
            return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        }
        var email = Get(Email)?.ToLowerInvariant();
        if (email is null || !email.Contains('@')) return null;
        return new DirectoryUser(externalId, email, Get(NameEn) ?? email, Get(NameAr), Get(EmployeeNo), Get(OrgUnitCode), Get(JobTitleEn),
            Get(ManagerEmail)?.ToLowerInvariant(), Get(EmploymentType), active, groups, raw);
    }
}
