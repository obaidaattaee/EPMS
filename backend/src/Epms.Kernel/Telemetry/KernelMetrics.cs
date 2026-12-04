using System.Diagnostics.Metrics;
using Hangfire;
using Microsoft.Extensions.Hosting;

namespace Epms.Kernel.Telemetry;

/// <summary>
/// Kernel metrics on the "Epms" meter (exported by OpenTelemetry; doc 12 §8, M00-US-13).
/// HTTP request metrics come from ASP.NET Core and get <c>tenant.id</c> and <c>module</c> tags from the tenant middleware.
/// </summary>
public static class KernelMetrics
{
    public const string MeterName = "Epms";
    internal static readonly Meter Meter = new(MeterName);

    /// <summary>Seconds from an event's commit to its dispatch by the worker, tagged tenant.id and module.</summary>
    internal static readonly Histogram<double> OutboxLag = Meter.CreateHistogram<double>(
        "epms.outbox.lag", unit: "s", description: "Time from event publish to dispatch");
}

/// <summary>Worker-only gauges read from Hangfire's monitoring API at export time.</summary>
internal sealed class JobQueueGauges(JobStorage storage) : IHostedService
{
    private readonly List<ObservableGauge<long>> _gauges = [];

    public Task StartAsync(CancellationToken ct)
    {
        _gauges.Add(KernelMetrics.Meter.CreateObservableGauge("epms.jobs.enqueued", () => Read(m => m.EnqueuedCount("default")),
            description: "Jobs waiting in the default queue"));
        _gauges.Add(KernelMetrics.Meter.CreateObservableGauge("epms.jobs.failed", () => Read(m => m.FailedCount()),
            description: "Jobs parked after exhausting retries (alert when > 0)"));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

    private long Read(Func<Hangfire.Storage.IMonitoringApi, long> f)
    {
        try { return f(storage.GetMonitoringApi()); }
        catch (Exception) { return -1; } // storage unreachable: readiness reports it; never break the exporter
    }
}
