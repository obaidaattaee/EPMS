using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Exc.Contracts;
using Epms.Modules.Int.Contracts;
using Epms.Modules.Int.Domain;
using Epms.Modules.Int.Infrastructure;
using Epms.Modules.Vio.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Epms.Modules.Int.Application;

/// <summary>Ticket bodies for ServiceNow and Jira (pure). Only ids, codes, dates and the fields the tenant chose; never a reporter (VIO-03).</summary>
public static class ItsmPayloads
{
    public sealed record Ticket(string Summary, string Description, string Correlation);

    public static Ticket ForException(string code, string riskLevel, DateOnly start, DateOnly expiry, string link) =>
        new($"EPMS exception {code} approved", $"Exception {code} (risk {riskLevel}) is approved from {start:yyyy-MM-dd} to {expiry:yyyy-MM-dd}.\n{link}", code);

    /// <summary>A case: the selected fields only. Any field that could name the reporter is dropped even if a caller passes it.</summary>
    public static Ticket ForCase(Guid caseId, IReadOnlyDictionary<string, string?> fields, string link)
    {
        var lines = fields.Where(kv => kv.Value is not null && !kv.Key.Contains("reporter", StringComparison.OrdinalIgnoreCase))
            .OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}: {kv.Value}");
        var reference = fields.TryGetValue("reference", out var r) && r is not null ? r : caseId.ToString("N")[..8];
        return new($"EPMS violation case {reference}", string.Join('\n', lines.Append(link)), caseId.ToString());
    }

    public static JsonObject ServiceNow(Ticket t) => new() { ["short_description"] = t.Summary, ["description"] = t.Description, ["correlation_id"] = t.Correlation };

    public static JsonObject Jira(Ticket t, string projectKey, string? issueType) => new()
    {
        ["fields"] = new JsonObject
        {
            ["project"] = new JsonObject { ["key"] = projectKey },
            ["summary"] = t.Summary,
            ["issuetype"] = new JsonObject { ["name"] = string.IsNullOrWhiteSpace(issueType) ? "Task" : issueType },
            ["labels"] = new JsonArray("epms"),
            // Atlassian Document Format: one paragraph per line.
            ["description"] = new JsonObject
            {
                ["type"] = "doc", ["version"] = 1,
                ["content"] = new JsonArray(t.Description.Split('\n').Select(l => (JsonNode?)new JsonObject
                {
                    ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = l }),
                }).ToArray()),
            },
        },
    };
}

public sealed record TicketDto(Guid Id, string System, string? ExternalId, string? Url, string ObjectType, Guid ObjectId, string Status, string? LastError,
    DateTimeOffset? LastSyncedAt, DateTimeOffset CreatedAt);

public sealed record PushTicketRequest(string? ObjectType, Guid? ObjectId, string? System);

/// <summary>ServiceNow / Jira (INT-09): creates tickets (idempotent per object and system), reads status callbacks.</summary>
internal sealed class ItsmService(IntDbContext db, IConnectorSettingsReader connectors, IOutboundHttp outbound, IUnitOfWork uow, IAuditWriter audit,
    IClock clock, ITenantContext tenant, IOptions<IntOptions> options, IOutbox outbox, IServiceProvider sp, ILogger<ItsmService> logger)
{
    public static readonly string[] Systems = [ConnectorKinds.ServiceNow, ConnectorKinds.Jira];

    private string Link(string path) => options.Value.WebFor(tenant.Tenant!.Slug) + path;

    /// <summary>Exc.Approved → a ticket in every connected ITSM system (SDC-07: the unique row makes a redelivery a no-op).</summary>
    public async Task OnExceptionApprovedAsync(ExceptionApproved e, CancellationToken ct)
    {
        foreach (var system in Systems)
        {
            if (await connectors.GetAsync(system, ct) is null) continue;
            if (await db.Tickets.AnyAsync(t => t.System == system && t.ObjectType == "exception" && t.ObjectId == e.ExceptionId, ct)) continue;
            await CreateAsync(system, "exception", e.ExceptionId,
                ItsmPayloads.ForException(e.Code, e.RiskLevel, e.StartDate, e.ExpiryDate, Link($"/exceptions/{Uri.EscapeDataString(e.Code)}")), ct);
        }
    }

    /// <summary>VIO-05: pushes a case the caller is on the team of; the payload is M16's (selected fields, never the reporter).</summary>
    public async Task<TicketDto> PushAsync(PushTicketRequest body, CancellationToken ct)
    {
        if (body.ObjectType != "case" || body.ObjectId is not { } caseId || body.System is not { } system || !Systems.Contains(system))
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["objectType"] = ["invalid"] });
        if (await connectors.GetAsync(system, ct) is null) throw new EpmsProblemException(422, "itsm_not_configured");
        var payload = await sp.GetRequiredService<ICaseExportService>().BuildPayloadAsync(caseId, ct);
        var existing = await db.Tickets.AsNoTracking().FirstOrDefaultAsync(t => t.System == system && t.ObjectType == "case" && t.ObjectId == caseId, ct);
        if (existing is { ExternalId: not null }) return ToDto(existing);
        var row = await CreateAsync(system, "case", caseId, ItsmPayloads.ForCase(caseId, payload, Link($"/cases/{caseId}")), ct);
        return ToDto(row);
    }

    public async Task<IReadOnlyList<TicketDto>> ListAsync(string? objectType, Guid? objectId, CancellationToken ct)
    {
        var q = db.Tickets.AsNoTracking();
        if (!string.IsNullOrEmpty(objectType)) q = q.Where(t => t.ObjectType == objectType);
        if (objectId is { } id) q = q.Where(t => t.ObjectId == id);
        return (await q.OrderByDescending(t => t.CreatedAt).Take(200).ToListAsync(ct)).Select(ToDto).ToList();
    }

    private async Task<ExternalTicket> CreateAsync(string system, string objectType, Guid objectId, ItsmPayloads.Ticket ticket, CancellationToken ct)
    {
        var s = await connectors.GetAsync(system, ct) ?? throw new EpmsProblemException(422, "itsm_not_configured");
        var row = await db.Tickets.FirstOrDefaultAsync(t => t.System == system && t.ObjectType == objectType && t.ObjectId == objectId, ct);
        if (row is null)
        {
            row = new ExternalTicket { Id = Guid.CreateVersion7(), System = system, ObjectType = objectType, ObjectId = objectId, Status = "pending", CreatedAt = clock.UtcNow };
            db.Tickets.Add(row);
        }
        try
        {
            var (id, url) = system == ConnectorKinds.ServiceNow ? await ServiceNowAsync(s, ticket, ct) : await JiraAsync(s, ticket, ct);
            (row.ExternalId, row.Url, row.Status, row.LastError, row.LastSyncedAt) = (id, url, "open", null, clock.UtcNow);
            await connectors.ReportAsync(system, true, null, ct);
        }
        catch (Exception e) when (e is ItsmException or HttpRequestException or OutboundBlockedException or TaskCanceledException)
        {
            var code = e switch { ItsmException i => i.Code, OutboundBlockedException o => o.Code, TaskCanceledException => "timeout", _ => "connection_failed" };
            (row.Status, row.LastError) = ("failed", code);
            await connectors.ReportAsync(system, false, code, ct);
            logger.LogWarning("ITSM ticket for {Type} {Id} on {System} failed: {Code}", objectType, objectId, system, code);
        }
        await uow.ExecuteAsync(_ =>
        {
            audit.Record("int.ticket.created", "int.external_ticket", row.Id.ToString(), after: new { system, objectType, objectId, row.ExternalId, row.Status });
            return Task.CompletedTask;
        }, ct);
        return row;
    }

    private async Task<(string Id, string Url)> ServiceNowAsync(ConnectorSettings s, ItsmPayloads.Ticket t, CancellationToken ct)
    {
        var baseUrl = s.Str("instanceUrl")!.TrimEnd('/');
        var table = string.IsNullOrWhiteSpace(s.Str("table")) ? "incident" : s.Str("table")!;
        using var http = await outbound.ClientAsync(ct);
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/now/table/{Uri.EscapeDataString(table)}")
        {
            Content = new StringContent(ItsmPayloads.ServiceNow(t).ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = Basic(s.Str("username") ?? "", s.Secret("password") ?? "");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) throw new ItsmException($"http_{(int)res.StatusCode}");
        var result = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct))?["result"] as JsonObject ?? throw new ItsmException("bad_response");
        var sysId = JsonCfg.Str(result, "sys_id") ?? throw new ItsmException("bad_response");
        return (JsonCfg.Str(result, "number") ?? sysId, $"{baseUrl}/nav_to.do?uri={Uri.EscapeDataString($"{table}.do?sys_id={sysId}")}");
    }

    private async Task<(string Id, string Url)> JiraAsync(ConnectorSettings s, ItsmPayloads.Ticket t, CancellationToken ct)
    {
        var baseUrl = s.Str("baseUrl")!.TrimEnd('/');
        using var http = await outbound.ClientAsync(ct);
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/rest/api/3/issue")
        {
            Content = new StringContent(ItsmPayloads.Jira(t, s.Str("projectKey") ?? "", s.Str("issueType")).ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = Basic(s.Str("email") ?? "", s.Secret("apiToken") ?? "");
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) throw new ItsmException($"http_{(int)res.StatusCode}");
        var key = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct))?["key"]?.GetValue<string>() ?? throw new ItsmException("bad_response");
        return (key, $"{baseUrl}/browse/{Uri.EscapeDataString(key)}");
    }

    internal static AuthenticationHeaderValue Basic(string user, string secret) =>
        new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{secret}")));

    /// <summary>Status callback (signed with the connector's callback secret): updates the ticket and publishes Int.ExternalTicketUpdated.</summary>
    public async Task<bool> CallbackAsync(string system, string body, string? signature, CancellationToken ct)
    {
        if (!Systems.Contains(system)) return false;
        var s = await connectors.GetAsync(system, ct);
        if (s?.Secret("callbackSecret") is not { Length: > 0 } secret || !WebhookSignature.Verify(secret, signature, body, clock.UtcNow)) return false;
        var o = JsonNode.Parse(body) as JsonObject ?? [];
        var externalId = JsonCfg.Str(o, "externalId");
        var status = JsonCfg.Str(o, "status")?.Trim();
        if (string.IsNullOrEmpty(externalId) || string.IsNullOrEmpty(status) || status.Length > 60) throw new EpmsProblemException(400, "validation_failed");
        await uow.ExecuteAsync(async c =>
        {
            foreach (var t in await db.Tickets.Where(t => t.System == system && t.ExternalId == externalId).ToListAsync(c))
            {
                if (t.Status == status) continue;
                (t.Status, t.LastSyncedAt) = (status, clock.UtcNow);
                outbox.Publish(new ExternalTicketUpdated(system, externalId, t.ObjectType, t.ObjectId, status));
                audit.Record("int.ticket.status_synced", "int.external_ticket", t.Id.ToString(), after: new { system, externalId, status });
            }
        }, ct);
        return true;
    }

    private static TicketDto ToDto(ExternalTicket t) => new(t.Id, t.System, t.ExternalId, t.Url, t.ObjectType, t.ObjectId, t.Status, t.LastError, t.LastSyncedAt, t.CreatedAt);
}

public sealed class ItsmException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

internal sealed class ItsmEventHandlers(ItsmService itsm) : IIntegrationEventHandler<ExceptionApproved>
{
    public Task HandleAsync(ExceptionApproved evt, CancellationToken ct) => itsm.OnExceptionApprovedAsync(evt, ct);
}
