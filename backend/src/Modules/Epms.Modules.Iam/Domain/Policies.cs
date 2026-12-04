using Epms.Kernel.Data;

namespace Epms.Modules.Iam.Domain;

/// <summary>Tenant SoD policy (BR-02, BR-09). Default ON; turning it OFF needs a reason and is audited.</summary>
public sealed class SodPolicy : ITenantOwned
{
    public Guid TenantId { get; set; }
    public bool BlockSelfApproval { get; set; } = true;
    public string? ChangedBy { get; set; }
    public DateTimeOffset? ChangedAt { get; set; }
    public string? Reason { get; set; }
    public long Version { get; set; } = 1;
}

/// <summary>Password, MFA, session and IP policy (IAM-02, IAM-07). Pushed to Keycloak on save.</summary>
public sealed class SecurityPolicy : ITenantOwned
{
    public Guid TenantId { get; set; }
    public int PwMinLength { get; set; } = 12;
    public int PwHistory { get; set; } = 10;
    public int LockoutAttempts { get; set; } = 5;
    public int LockoutMinutes { get; set; } = 15;
    public bool MfaRequiredLocal { get; set; } = true;
    public bool MfaRequiredExternal { get; set; } = true;
    public bool BlockReusedPasswords { get; set; } = true;
    public bool NotifyNewDevice { get; set; } = true;
    public bool LocalAccountsEnabled { get; set; } = true;
    public int SessionTimeoutMin { get; set; } = 30;
    public int MaxConcurrentSessions { get; set; } = 3;
    public List<System.Net.IPNetwork> IpAllowlist { get; set; } = [];
    public long Version { get; set; } = 1;
    public string? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }

    public static readonly int[] TimeoutChoices = [15, 30, 60, 120];
}

/// <summary>Audit and UI mirror of a BFF session (the live session lives in Valkey).</summary>
public sealed class UserSession : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public string AuthMethod { get; set; } = "sso";
    public string? IdpAlias { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public System.Net.IPAddress? Ip { get; set; }
    public string? UserAgent { get; set; }
    public string? DeviceLabel { get; set; }
    public string? City { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public string? RevokedBy { get; set; }
    public string? RevokeReason { get; set; }
    public bool Active => RevokedAt is null;
}

/// <summary>Mirror of a Keycloak identity provider linked to the tenant's Organization (IAM-01).</summary>
public sealed class IdpConnection : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Kind { get; set; } = "saml";
    public string DisplayName { get; set; } = "";
    public string KeycloakAlias { get; set; } = "";
    public string Status { get; set; } = "active";
    public bool WithScim { get; set; }
    public string? MetadataUrl { get; set; }
    public DateTimeOffset? CertExpiresAt { get; set; }
    public string AttributeMapping { get; set; } = "{}";
    public string GroupRoleMappings { get; set; } = "[]";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public long Version { get; set; } = 1;
}
