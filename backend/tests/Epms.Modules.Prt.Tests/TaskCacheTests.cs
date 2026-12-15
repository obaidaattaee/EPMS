using Epms.Kernel.Api;
using Epms.Kernel.Tasks;
using Epms.Modules.Prt.Application;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace Epms.Modules.Prt.Tests;

/// <summary>G-M12-4: the My Tasks feed is cached per user (TTL 60 s) and every change in the tenant invalidates it.</summary>
public class TaskCacheTests
{
    private sealed class CountingFeed(params string[] partial) : ITaskFeed
    {
        public int Calls;
        public Task<TaskFeedResult> CollectAsync(TaskRequest request, CancellationToken ct)
        {
            Calls++;
            var item = new TaskItem($"attest:{Calls}", TaskTypes.Attest, Guid.NewGuid(), "POL-1", "Read", null, null, null, null, TaskStatuses.Open, "book", "navy", "/x", "read");
            return Task.FromResult(new TaskFeedResult([item], partial));
        }
    }

    private sealed class MemoryCache(bool broken = false) : ITenantCache
    {
        public readonly Dictionary<string, (string Value, TimeSpan Ttl)> Entries = [];
        public Task<string?> GetAsync(string key, CancellationToken ct = default) =>
            broken ? throw new InvalidOperationException("valkey down") : Task.FromResult(Entries.TryGetValue(key, out var e) ? e.Value : null);
        public Task SetAsync(string key, string value, TimeSpan ttl, CancellationToken ct = default) { if (broken) throw new InvalidOperationException(); Entries[key] = (value, ttl); return Task.CompletedTask; }
        public Task RemoveAsync(string key, CancellationToken ct = default) { Entries.Remove(key); return Task.CompletedTask; }
        public string KeyFor(string key) => $"t:test:{key}";
    }

    private static TaskRequest Request(Guid user, params string[] perms) =>
        new(user, perms.ToDictionary(p => p, _ => (IReadOnlySet<string>)new HashSet<string> { "all" }), "en", DateTimeOffset.UtcNow);

    [Fact]
    public async Task A_second_load_within_the_ttl_is_served_from_the_cache()
    {
        var feed = new CountingFeed();
        var cache = new MemoryCache();
        var sut = new CachedTaskFeed(feed, cache, NullLogger<CachedTaskFeed>.Instance);
        var user = Guid.NewGuid();
        var first = await sut.CollectAsync(Request(user, "att.attest"), default);
        var second = await sut.CollectAsync(Request(user, "att.attest"), default);
        Assert.Equal(1, feed.Calls);
        Assert.Equal(first.Items.Single().Key, second.Items.Single().Key);
        Assert.Equal(TimeSpan.FromSeconds(60), cache.Entries.Values.Single().Ttl);
    }

    [Fact]
    public async Task Users_permissions_and_tenant_changes_each_get_a_fresh_feed()
    {
        var feed = new CountingFeed();
        var cache = new MemoryCache();
        var sut = new CachedTaskFeed(feed, cache, NullLogger<CachedTaskFeed>.Instance);
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        await sut.CollectAsync(Request(a, "att.attest"), default);
        await sut.CollectAsync(Request(b, "att.attest"), default); // another user
        await sut.CollectAsync(Request(a, "att.attest", "wf.approve"), default); // a role change
        Assert.Equal(3, feed.Calls);
        await CachedTaskFeed.InvalidateTenantAsync(cache, default); // any change in the tenant
        await sut.CollectAsync(Request(a, "att.attest"), default);
        Assert.Equal(4, feed.Calls);
    }

    [Fact]
    public async Task A_partial_feed_is_never_cached_and_a_broken_cache_falls_back_to_the_sources()
    {
        var partial = new CountingFeed("review");
        var sut = new CachedTaskFeed(partial, new MemoryCache(), NullLogger<CachedTaskFeed>.Instance);
        var user = Guid.NewGuid();
        await sut.CollectAsync(Request(user), default);
        await sut.CollectAsync(Request(user), default);
        Assert.Equal(2, partial.Calls);

        var feed = new CountingFeed();
        var down = new CachedTaskFeed(feed, new MemoryCache(broken: true), NullLogger<CachedTaskFeed>.Instance);
        Assert.Single((await down.CollectAsync(Request(user), default)).Items);
    }

    [Theory]
    [InlineData("POST", "/api/v1/att/acknowledgments", 200, true)]
    [InlineData("DELETE", "/api/v1/exceptions/x/attachments/y", 204, true)]
    [InlineData("GET", "/api/v1/prt/tasks", 200, false)]
    [InlineData("POST", "/api/v1/wf/tasks/x/decision", 422, false)]
    [InlineData("PUT", "/api/v1/kernel/files/x/content", 204, false)]
    public void Only_successful_api_changes_invalidate(string method, string path, int status, bool expected) =>
        Assert.Equal(expected, TaskCacheInvalidation.Invalidates(method, new PathString(path), status));
}
