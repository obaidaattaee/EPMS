using System.Text.Json.Nodes;
using Epms.Kernel.Data;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Int.Contracts;
using Epms.Modules.Int.Domain;
using Epms.Modules.Int.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Epms.Modules.Int.Application;

/// <summary>
/// M20 seed (§11), idempotent. Every seeded tenant: the flags `api.public` and `siem.streaming` on before M19 records plans (the Int module
/// seeds before Ten, which keeps flags that existed before plans as overrides).
/// Nour: the three API clients of the mockup with synthetic 30-day call counts (their secrets are random and never shown: demo step 2 creates
/// its own client), and the two webhooks with 14 days of delivery history for the chart.
/// </summary>
internal static class IntSeeder
{
    public static async Task SeedAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        var session = sp.GetRequiredService<DbSession>();
        var conn = await session.OpenAsync(ct);
        // Only tenants seeded before plans existed (they already carry flags): a tenant provisioned on a plan gets its flags from the plan alone.
        bool preplan;
        await using (var any = new NpgsqlCommand("SELECT count(*) FROM kernel.feature_flag", conn))
            preplan = (long)(await any.ExecuteScalarAsync(ct))! > 0;
        foreach (var key in preplan ? new[] { IntFlags.ApiPublic, IntFlags.SiemStreaming } : [])
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO kernel.feature_flag (tenant_id, key, enabled, source) VALUES ($1, $2, true, 'override')
                ON CONFLICT (tenant_id, key) DO NOTHING
                """, conn);
            cmd.Parameters.Add(new NpgsqlParameter { Value = tenant.Id });
            cmd.Parameters.Add(new NpgsqlParameter { Value = key });
            await cmd.ExecuteNonQueryAsync(ct);
        }
        if (tenant.Slug != "nour") return;

        var db = sp.GetRequiredService<IntDbContext>();
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var secrets = sp.GetRequiredService<SecretBox>();
        var now = sp.GetRequiredService<IClock>().UtcNow;
        if (await db.ApiClients.AnyAsync(ct)) return;

        await uow.ExecuteAsync(async c =>
        {
            var clients = new (string Name, string ClientId, string[] Scopes, int Daily)[]
            {
                ("GRC sync", "cl_7f3a92c1", ["documents.read", "mappings.read"], 412),
                ("ServiceNow", "cl_2b8e41d0", ["cases.write", "exceptions.write"], 57),
                ("BI feed", "cl_c03f77aa", ["reports.read"], 96),
            };
            var i = 0;
            foreach (var (name, clientId, scopes, daily) in clients)
            {
                var secret = Credentials.NewSecret(Credentials.ClientSecretPrefix);
                var row = new ApiClient
                {
                    Id = Guid.CreateVersion7(), Name = name, ClientId = clientId, SecretHash = Credentials.Hash(secret), SecretLast4 = Credentials.Last4(secret),
                    Scopes = scopes, CreatedAt = now.AddDays(-120 + 20 * i), LastUsedAt = now.AddHours(-1 - i),
                };
                db.ApiClients.Add(row);
                // Parent rows first: no EF navigations, so the foreign keys need an explicit flush.
                await uow.FlushAsync(c);
                for (var d = 1; d <= 30; d++)
                    db.ApiUsage.Add(new ApiClientUsage { ClientId = row.Id, Day = DateOnly.FromDateTime(now.AddDays(-d).UtcDateTime), Calls = daily + (d * 37 + i * 11) % (daily / 3 + 1) });
                i++;
            }

            var hooks = new (string Url, string[] Events, int PerDay, int FailEvery)[]
            {
                ("https://grc.nour.example/epms", [WebhookCatalogue.DocumentPublished, "exception.*"], 9, 23),
                ("https://hooks.servicenow.example/epms", [WebhookCatalogue.ViolationCreated], 2, 9),
            };
            var n = 0;
            foreach (var (url, events, perDay, failEvery) in hooks)
            {
                var sub = new WebhookSubscription
                {
                    Id = Guid.CreateVersion7(), Url = url, Events = events, SecretEnc = await secrets.SealOneAsync(Credentials.NewSecret(Credentials.WebhookSecretPrefix), c),
                    Active = true, CreatedAt = now.AddDays(-60), UpdatedAt = now.AddDays(-60),
                };
                db.Webhooks.Add(sub);
                await uow.FlushAsync(c);
                var attempts = new List<WebhookAttempt>();
                for (var day = 13; day >= 0; day--)
                    for (var k = 0; k < perDay + (day % 3); k++)
                    {
                        n++;
                        var at = now.Date.AddDays(-day).AddHours(8 + k % 9).AddMinutes(n % 50);
                        var atOffset = new DateTimeOffset(at, TimeSpan.Zero);
                        if (atOffset > now) atOffset = now.AddMinutes(-n % 30 - 1);
                        // A wildcard subscription receives concrete events: exception.* shows as exception.approved.
                        var type = events[k % events.Length] is var e && e.EndsWith(".*", StringComparison.Ordinal) ? WebhookCatalogue.ExceptionApproved : e;
                        var data = new JsonObject { ["seed"] = true };
                        var d = WebhookFanout.NewDelivery(sub.Id, Guid.CreateVersion7(), type, atOffset, tenant.Slug, data, atOffset);
                        var failed = n % failEvery == 0;
                        d.Attempt = failed ? 3 : 1;
                        d.Status = failed ? (day > 1 ? DeliveryStatus.Dead : DeliveryStatus.Failed) : DeliveryStatus.Delivered;
                        d.HttpStatus = failed ? 503 : 200;
                        d.LatencyMs = 80 + n % 140;
                        d.DeliveredAt = failed ? null : atOffset.AddMilliseconds(d.LatencyMs.Value);
                        d.NextAttemptAt = d.Status == DeliveryStatus.Failed ? now.AddHours(2) : null;
                        d.LastError = failed ? "http_503" : null;
                        d.UpdatedAt = atOffset;
                        db.Deliveries.Add(d);
                        for (var a = 1; a <= d.Attempt; a++)
                            attempts.Add(new WebhookAttempt
                            {
                                Id = Guid.CreateVersion7(), DeliveryId = d.Id, Attempt = a, At = atOffset.AddMinutes((1 << a) - 2), HttpStatus = d.HttpStatus,
                                LatencyMs = d.LatencyMs, Error = d.LastError,
                            });
                    }
                await uow.FlushAsync(c);
                db.Attempts.AddRange(attempts);
            }
        }, ct);
    }
}
