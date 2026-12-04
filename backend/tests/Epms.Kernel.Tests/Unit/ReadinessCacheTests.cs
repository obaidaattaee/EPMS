using Epms.Host;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Epms.Kernel.Tests.Unit;

public sealed class ReadinessCacheTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Probes_once_within_ttl_and_again_after()
    {
        var cache = new ReadinessCache();
        var calls = 0;
        Task<HealthCheckResult> Probe() { calls++; return Task.FromResult(HealthCheckResult.Healthy()); }

        await cache.GetAsync(T0, Probe);
        await cache.GetAsync(T0.AddSeconds(4), Probe);
        Assert.Equal(1, calls);
        await cache.GetAsync(T0 + ReadinessCache.Ttl, Probe);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Concurrent_callers_share_one_probe()
    {
        var cache = new ReadinessCache();
        var calls = 0;
        var gate = new TaskCompletionSource();
        async Task<HealthCheckResult> Probe() { Interlocked.Increment(ref calls); await gate.Task; return HealthCheckResult.Unhealthy(); }

        var all = Enumerable.Range(0, 20).Select(_ => cache.GetAsync(T0, Probe)).ToArray();
        gate.SetResult();
        var results = await Task.WhenAll(all);
        Assert.Equal(1, calls);
        Assert.All(results, r => Assert.Equal(HealthStatus.Unhealthy, r.Status));
    }
}
