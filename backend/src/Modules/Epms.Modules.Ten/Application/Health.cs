using System.Globalization;
using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Time;
using Epms.Modules.Ten.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Epms.Modules.Ten.Application;

public sealed record ServiceDayDto(string Day, string Status);
public sealed record ServiceHealthDto(string Key, string Status, int P95Ms, double UptimePct, IReadOnlyList<ServiceDayDto> Days);
public sealed record LatencyPoint(string Hour, int Api, int Search);
public sealed record IncidentDto(Guid Id, string Service, string Severity, string TitleEn, string TitleAr, DateTimeOffset StartedAt, int DurationMinutes);
public sealed record HealthDto(string Status, double Uptime90d, DateTimeOffset CheckedAt, IReadOnlyList<string> Regions, IReadOnlyList<ServiceHealthDto> Services,
    IReadOnlyList<LatencyPoint> Latency, int SloMs, IReadOnlyList<IncidentDto> Incidents);
public sealed record CreateIncidentRequest(string? Service, string? Severity, string? TitleEn, string? TitleAr, DateTimeOffset? StartedAt, int? DurationMinutes);

/// <summary>
/// Platform health (NFR-OBS-01 operator view): 90 daily bars per service from ten.service_day, today's status and p95 from Prometheus when
/// configured (Epms:Ten:PrometheusUrl), incidents. A p95 above the 500 ms SLO marks the day degraded (amber).
/// </summary>
public sealed class HealthService(PlatformDb db, OperatorContext ctx, OperatorAudit audit, IClock clock, IOptions<TenOptions> options,
    IHttpClientFactory http, ILogger<HealthService> log)
{
    public static readonly IReadOnlyList<string> ServiceKeys = ["web", "api", "search", "ai", "notifications", "filescan"];
    public const int SloMs = 500;

    public async Task<HealthDto> GetAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var from = today.AddDays(-89);
        var live = await PrometheusP95Async(ct);
        if (live.Count > 0)
            foreach (var (svc, p95) in live)
                await Sql.ExecAsync(conn, null, """
                    INSERT INTO ten.service_day (service, day, status, p95_ms, uptime_pct) VALUES ($1, $2, $3, $4, 100)
                    ON CONFLICT (service, day) DO UPDATE SET p95_ms = EXCLUDED.p95_ms,
                        status = CASE WHEN ten.service_day.status = 'down' THEN 'down' ELSE EXCLUDED.status END
                    """, ct, svc, today, p95 > SloMs ? "degraded" : "up", p95);
        var rows = await Sql.ListAsync(conn, null, "SELECT service, day, status, p95_ms, uptime_pct::float8 FROM ten.service_day WHERE day >= $1 ORDER BY service, day",
            r => (Svc: r.GetString(0), Day: r.GetFieldValue<DateOnly>(1), Status: r.GetString(2), P95: r.I(3), Up: r.IsDBNull(4) ? 100 : r.GetDouble(4)), ct, from);
        var services = ServiceKeys.Select(k =>
        {
            var mine = rows.Where(r => r.Svc == k).ToDictionary(r => r.Day);
            var days = Enumerable.Range(0, 90).Select(i => from.AddDays(i))
                .Select(d => new ServiceDayDto(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), mine.TryGetValue(d, out var x) ? x.Status : "up")).ToList();
            var last = mine.Values.OrderByDescending(v => v.Day).FirstOrDefault();
            var uptime = mine.Count == 0 ? 100 : Math.Round(mine.Values.Average(v => v.Up), 2);
            var status = mine.TryGetValue(today, out var t) ? t.Status : "up";
            return new ServiceHealthDto(k, status, last.P95 ?? 0, uptime, days);
        }).ToList();
        var overall = services.Any(s => s.Status == "down") ? "outage" : services.Any(s => s.Status == "degraded") ? "degraded" : "operational";
        var latency = Enumerable.Range(0, 24).Select(i =>
        {
            var hour = new DateTimeOffset(clock.UtcNow.Year, clock.UtcNow.Month, clock.UtcNow.Day, clock.UtcNow.Hour, 0, 0, TimeSpan.Zero).AddHours(i - 23);
            var api = services.First(s => s.Key == "api").P95Ms;
            var search = services.First(s => s.Key == "search").P95Ms;
            // Hourly shape around the recorded p95 (a smooth daily curve) until the Prometheus range query lands with M23 dashboards.
            var wave = Math.Sin((hour.Hour - 6) / 24.0 * 2 * Math.PI);
            return new LatencyPoint(hour.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture), (int)Math.Max(1, api * (0.85 + 0.15 * wave)),
                (int)Math.Max(1, search * (0.8 + 0.2 * wave)));
        }).ToList();
        var incidents = await Sql.ListAsync(conn, null, """
            SELECT id, service, severity, title_en, title_ar, started_at, duration_minutes FROM ten.incident ORDER BY started_at DESC LIMIT 20
            """, r => new IncidentDto(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetFieldValue<DateTimeOffset>(5), r.GetInt32(6)), ct);
        var uptime90 = rows.Count == 0 ? 100 : Math.Round(rows.Average(r => r.Up), 2);
        return new HealthDto(overall, uptime90, clock.UtcNow, options.Value.Regions, services, latency, SloMs, incidents);
    }

    /// <summary>p95 per service over the last 15 minutes from Prometheus (http.server.request.duration by module), when configured.</summary>
    private async Task<Dictionary<string, int>> PrometheusP95Async(CancellationToken ct)
    {
        var result = new Dictionary<string, int>();
        if (string.IsNullOrWhiteSpace(options.Value.PrometheusUrl)) return result;
        try
        {
            var q = "histogram_quantile(0.95, sum by (le, module) (rate(http_server_request_duration_seconds_bucket[15m])))";
            using var res = await http.CreateClient("ten-prometheus").GetAsync($"{options.Value.PrometheusUrl!.TrimEnd('/')}/api/v1/query?query={Uri.EscapeDataString(q)}", ct);
            if (!res.IsSuccessStatusCode) return result;
            var json = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            foreach (var s in json.RootElement.GetProperty("data").GetProperty("result").EnumerateArray())
            {
                var module = s.GetProperty("metric").TryGetProperty("module", out var m) ? m.GetString() : null;
                var key = module switch { "lib" => "search", "ntf" => "notifications", "ai" => "ai", "kernel" => "filescan", null => null, _ => "api" };
                if (key is null || !double.TryParse(s.GetProperty("value")[1].GetString(), CultureInfo.InvariantCulture, out var v) || double.IsNaN(v)) continue;
                result[key] = Math.Max(result.GetValueOrDefault(key), (int)(v * 1000));
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            log.LogWarning("Prometheus unavailable for the health page: {Message}", e.Message);
        }
        return result;
    }

    public async Task<IncidentDto> AddIncidentAsync(CreateIncidentRequest r, CancellationToken ct)
    {
        var op = ctx.Required;
        var errors = new Dictionary<string, string[]>();
        if (r.Service is null || !ServiceKeys.Contains(r.Service)) errors["service"] = [string.Join(", ", ServiceKeys)];
        if (r.Severity is not ("degraded" or "outage" or "maintenance")) errors["severity"] = ["degraded, outage or maintenance"];
        Validation.Text(errors, "titleEn", r.TitleEn, 3, 200);
        if (r.TitleAr is { Length: > 200 }) errors["titleAr"] = ["max 200"];
        if (r.DurationMinutes is null or < 0 or > 100_000) errors["durationMinutes"] = ["0-100000"];
        Validation.Require(errors);
        var started = r.StartedAt ?? clock.UtcNow;
        var id = Guid.CreateVersion7();
        await db.InTransactionAsync(async (conn, tx) =>
        {
            await Sql.ExecAsync(conn, tx, """
                INSERT INTO ten.incident (id, service, severity, title_en, title_ar, started_at, duration_minutes, created_by) VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
                """, ct, id, r.Service, r.Severity, r.TitleEn!.Trim(), string.IsNullOrWhiteSpace(r.TitleAr) ? r.TitleEn.Trim() : r.TitleAr.Trim(), started,
                r.DurationMinutes!.Value, op.ActorId);
            var status = r.Severity == "outage" ? "down" : r.Severity == "degraded" ? "degraded" : "up";
            if (status != "up")
                await Sql.ExecAsync(conn, tx, """
                    INSERT INTO ten.service_day (service, day, status) VALUES ($1, $2, $3)
                    ON CONFLICT (service, day) DO UPDATE SET status = CASE WHEN ten.service_day.status = 'down' THEN 'down' ELSE EXCLUDED.status END
                    """, ct, r.Service, DateOnly.FromDateTime(started.UtcDateTime), status);
            await audit.PlatformAsync(op, "platform.incident_added", "incident", id.ToString(), null, null, new { r.Service, r.Severity, r.TitleEn }, ct, conn, tx);
            return true;
        }, ct);
        return new IncidentDto(id, r.Service!, r.Severity!, r.TitleEn!.Trim(), string.IsNullOrWhiteSpace(r.TitleAr) ? r.TitleEn.Trim() : r.TitleAr.Trim(), started, r.DurationMinutes!.Value);
    }
}
