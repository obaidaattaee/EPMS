using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Epms.Kernel.Events;
using Epms.Modules.Iam.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Kernel.Tests.Integration;

/// <summary>G-M01-3 (IAM-02): Keycloak lockouts become auth.lockout audit records; a sign-in from a new device raises a notice.</summary>
[Collection("epms")]
public sealed class IamSecurityEventTests(EpmsFixture f)
{
    private sealed class FakeEvents(params LockoutEvent[] events) : IIdentityEvents
    {
        public Task<IReadOnlyList<LockoutEvent>> LockoutsSinceAsync(DateTimeOffset since, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<LockoutEvent>>([.. events.Where(e => e.At >= since)]);
    }

    /// <summary>Notifications are delivered after commit (outbox → handler jobs).</summary>
    private async Task DispatchAsync()
    {
        var dispatcher = ActivatorUtilities.CreateInstance<OutboxDispatcher>(f.Services);
        for (var i = 0; i < 4; i++)
        {
            while (await dispatcher.DispatchTenantAsync(f.Nour.Id, default) > 0) { }
            await f.DrainJobsAsync();
        }
    }

    private async Task<Guid> UserIdAsync(string persona) =>
        (await f.Client(user: persona).GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("userId").GetGuid();

    [Fact]
    public async Task Lockouts_of_this_tenants_users_are_audited_once()
    {
        var userId = await UserIdAsync("u02");
        var wasNull = await f.ScalarAsync($"SELECT count(*) FROM iam.\"user\" WHERE id = '{userId}' AND keycloak_sub IS NULL") == 1;
        var sub = $"kc-{Guid.NewGuid():N}";
        await f.ScalarAsync($"UPDATE iam.\"user\" SET keycloak_sub = '{sub}' WHERE id = '{userId}' AND keycloak_sub IS NULL");
        var linked = await f.ScalarAsync($"SELECT count(*) FROM iam.\"user\" WHERE id = '{userId}' AND keycloak_sub = '{sub}'") == 1;
        try
        {
            Assert.True(linked, "u02 already has a Keycloak subject in this fixture");
            var at = DateTimeOffset.UtcNow.AddMinutes(-3);
            var events = new FakeEvents(new LockoutEvent(sub, at, "10.1.2.3", false), new LockoutEvent($"other-tenant-{Guid.NewGuid():N}", at, null, false));
            for (var run = 0; run < 2; run++) // a second run (overlapping window) records nothing new
            {
                await using var scope = await f.TenantScope(f.Nour);
                var job = ActivatorUtilities.CreateInstance<LockoutSyncJob>(scope.ServiceProvider, (IIdentityEvents)events);
                await job.RunAsync(new TenantJobContext(f.Nour.Id, $"lockout-{run}", null), default);
            }
            Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE action = 'auth.lockout' AND object_id = '{userId}'", f.Nour.Id));
        }
        finally
        {
            if (wasNull) await f.ScalarAsync($"UPDATE iam.\"user\" SET keycloak_sub = NULL WHERE id = '{userId}'");
        }
    }

    [Fact]
    public async Task A_sign_in_from_a_device_never_seen_before_raises_a_notice()
    {
        var userId = await UserIdAsync("u17");
        const string Mac = "Mozilla/5.0 (Macintosh; Intel Mac OS X 14_5) AppleWebKit/605.1.15 (KHTML, like Gecko) Chrome/131.0 Safari/605.1.15";
        const string Win = "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:133.0) Gecko/20100101 Firefox/133.0";
        Task<long> Notices() => f.ScalarAsync($"SELECT count(*) FROM ntf.notification WHERE user_id = '{userId}' AND event_key = 'auth.new_device'", f.Nour.Id);

        async Task SignInAsync(string ua)
        {
            await using var scope = await f.TenantScope(f.Nour);
            await scope.ServiceProvider.GetRequiredService<SessionService>().StartAsync(userId, "local", null, IPAddress.Parse("10.9.8.7"), ua, null, default);
        }

        await SignInAsync(Mac); // first or known: no notice for this device after it has been seen once
        await DispatchAsync();
        var before = await Notices();
        await SignInAsync(Mac);
        await DispatchAsync();
        Assert.Equal(before, await Notices());
        await SignInAsync(Win);
        for (var i = 0; i < 20 && await Notices() == before; i++) { await DispatchAsync(); await Task.Delay(250); }
        Assert.Equal(before + 1, await Notices());
        Assert.True(await f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE action = 'auth.new_device' AND after::text LIKE '%Firefox%' AND after::text LIKE '%{userId}%'", f.Nour.Id) >= 1);
    }
}
