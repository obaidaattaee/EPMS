using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Epms.Kernel.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Kernel.Tests.Integration;

/// <summary>M00-US-13: one trace from HTTP to the worker handler; JSON logs carry traceId and never content or PII.</summary>
[Collection("epms")]
public sealed class ObservabilityTests(EpmsFixture f)
{
    [Fact]
    public async Task One_trace_spans_http_sql_outbox_and_worker_handler()
    {
        var spans = new ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name is "Microsoft.AspNetCore" or "Npgsql" or "Epms.Outbox",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Add,
        };
        ActivitySource.AddActivityListener(listener);

        var dispatcher = ActivatorUtilities.CreateInstance<OutboxDispatcher>(f.Services);
        // Flush earlier tests' messages: one call dispatches at most a batch of 100, so loop until the backlog is empty.
        while (await dispatcher.DispatchTenantAsync(f.Nour.Id, default) > 0) { }
        await f.DrainJobsAsync();
        spans.Clear();

        var res = await f.Client().PostAsJsonAsync("/api/v1/sample/items", new { code = "TRACE-1", name = "Traced" });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        while (await dispatcher.DispatchTenantAsync(f.Nour.Id, default) > 0) { }
        await f.DrainJobsAsync();

        var http = Assert.Single(spans, a => a.Source.Name == "Microsoft.AspNetCore" && a.Kind == ActivityKind.Server
            && a.GetTagItem("tenant.id") as string == f.Nour.Id.ToString());
        var trace = http.TraceId;
        Assert.Contains(spans, a => a.Source.Name == "Npgsql" && a.TraceId == trace);
        var dispatch = Assert.Single(spans, a => a.DisplayName == "outbox dispatch Sample.ItemCreated" && a.TraceId == trace);
        var handle = Assert.Single(spans, a => a.DisplayName == "handle Sample.ItemCreated" && a.TraceId == trace);
        foreach (var a in new[] { dispatch, handle })
        {
            Assert.Equal(f.Nour.Id.ToString(), a.GetTagItem("tenant.id"));
            Assert.Equal("sample", a.GetTagItem("module"));
        }
    }

    [Fact]
    public async Task Logs_are_json_with_trace_id_and_hold_no_content_or_pii()
    {
        const string sentinel = "SENTINEL-PII-7f3a9c";
        f.Logs.Events.Clear();
        var c = f.Client();
        var created = await c.PostAsJsonAsync($"/api/v1/sample/items?note={sentinel}",
            new { code = "LOG-1", name = $"Name {sentinel}", description = $"Body text {sentinel} jane.doe@example.com" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var invalid = await c.PostAsJsonAsync("/api/v1/sample/items", new { code = "", name = sentinel });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        await f.DrainJobsAsync();

        var events = f.Logs.Events.ToArray();
        var requests = events.Where(e => e.Event.MessageTemplate.Text.StartsWith("HTTP ", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(requests);
        Assert.All(requests, e =>
        {
            Assert.NotNull(e.Event.TraceId);
            Assert.StartsWith("{", e.Json);
            Assert.Contains("\"@tr\":", e.Json);
        });
        Assert.DoesNotContain(events, e => e.Json.Contains(sentinel, StringComparison.Ordinal));
        Assert.DoesNotContain(events, e => e.Json.Contains("jane.doe@example.com", StringComparison.Ordinal));
    }
}

[Collection("epms")]
public sealed class MetricsTests(EpmsFixture f)
{
    [Fact]
    public async Task Request_and_outbox_metrics_carry_tenant_and_module()
    {
        var seen = new ConcurrentBag<(string Name, Dictionary<string, object?> Tags)>();
        using var listener = new System.Diagnostics.Metrics.MeterListener
        {
            InstrumentPublished = (i, l) =>
            {
                if (i.Meter.Name is "Epms" or "Microsoft.AspNetCore.Hosting") l.EnableMeasurementEvents(i);
            },
        };
        listener.SetMeasurementEventCallback<double>((i, _, tags, _) =>
            seen.Add((i.Name, tags.ToArray().ToDictionary(t => t.Key, t => t.Value))));
        listener.Start();

        var dispatcher = ActivatorUtilities.CreateInstance<OutboxDispatcher>(f.Services);
        var res = await f.Client().PostAsJsonAsync("/api/v1/sample/items", new { code = "METRIC-1", name = "Measured" });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        // Drain the whole backlog: other tests may have left events queued ahead of this one.
        while (await dispatcher.DispatchTenantAsync(f.Nour.Id, default) > 0) { }
        await f.DrainJobsAsync();
        listener.RecordObservableInstruments();

        var tenant = f.Nour.Id.ToString();
        Assert.Contains(seen, m => m.Name == "http.server.request.duration"
            && Equals(m.Tags.GetValueOrDefault("tenant.id"), tenant) && Equals(m.Tags.GetValueOrDefault("module"), "sample"));
        Assert.Contains(seen, m => m.Name == "epms.outbox.lag"
            && Equals(m.Tags.GetValueOrDefault("tenant.id"), tenant) && Equals(m.Tags.GetValueOrDefault("module"), "sample"));
    }
}
