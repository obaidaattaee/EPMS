using Epms.Modules.Iam.Application;

namespace Epms.Modules.Iam.Tests;

/// <summary>G-M01-3 (IAM-02): new-device rule and Keycloak lockout events.</summary>
public sealed class SecurityEventRuleTests
{
    [Fact]
    public void A_new_device_is_one_never_signed_in_from_and_the_first_sign_in_is_not_one()
    {
        Assert.False(SessionService.IsNewDevice([], "Chrome · macOS", "ua1"));
        Assert.False(SessionService.IsNewDevice([("Chrome · macOS", "ua-old")], "Chrome · macOS", "ua-new")); // a browser update is the same device
        Assert.True(SessionService.IsNewDevice([("Chrome · macOS", "ua1")], "Firefox · Windows", "ua2"));
        Assert.True(SessionService.IsNewDevice([(null, "curl/8")], null, "curl/9"));
    }

    [Fact]
    public void Keycloak_lockout_events_are_read_and_other_events_ignored()
    {
        var events = System.Text.Json.Nodes.JsonNode.Parse("""
            [{"time":1765843200000,"type":"USER_DISABLED_BY_TEMPORARY_LOCKOUT","userId":"kc-1","ipAddress":"10.0.0.1"},
             {"time":1765843300000,"type":"LOGIN_ERROR","userId":"kc-1"},
             {"time":1765843400000,"type":"USER_DISABLED_BY_PERMANENT_LOCKOUT","userId":"kc-2"},
             {"time":1765843500000,"type":"USER_DISABLED_BY_TEMPORARY_LOCKOUT"}]
            """)!.AsArray();
        var list = Epms.Modules.Iam.Infrastructure.KeycloakIdentityAdmin.ParseLockouts(events).ToList();
        Assert.Equal(["kc-1", "kc-2"], list.Select(e => e.Subject));
        Assert.Equal([false, true], list.Select(e => e.Permanent));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1765843200000), list[0].At);
    }
}
