using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Tenancy;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Epms.Kernel.Flags
{
    /// <summary>Plan- and tenant-level feature flags (TEN-04). Unknown flags are off.</summary>
    public interface IFeatureFlags
    {
        Task<bool> IsEnabledAsync(string key, CancellationToken ct = default);
        Task<IReadOnlyDictionary<string, bool>> AllAsync(CancellationToken ct = default);
        Task RequireAsync(string key, CancellationToken ct = default);
    }

    public static class KernelFlags
    {
        public const string Sample = "kernel.sample";
        public const string AiAssistant = "ai.assistant";
        /// <summary>M14 exceptions (plan-gated, TEN-04): the whole module is hidden when off.</summary>
        public const string Exceptions = "exceptions";
    }

    internal sealed class FeatureFlags(DbSession session, ITenantContext tenant) : IFeatureFlags
    {
        private IReadOnlyDictionary<string, bool>? _cache;

        public async Task<bool> IsEnabledAsync(string key, CancellationToken ct = default) =>
            (await AllAsync(ct)).TryGetValue(key, out var on) && on;

        public async Task<IReadOnlyDictionary<string, bool>> AllAsync(CancellationToken ct = default)
        {
            if (_cache is not null) return _cache;
            _ = tenant.TenantId;
            var conn = await session.OpenAsync(ct);
            await using var cmd = new NpgsqlCommand("SELECT key, enabled FROM kernel.feature_flag ORDER BY key", conn, session.Transaction);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            var d = new Dictionary<string, bool>();
            while (await r.ReadAsync(ct)) d[r.GetString(0)] = r.GetBoolean(1);
            return _cache = d;
        }

        public async Task RequireAsync(string key, CancellationToken ct = default)
        {
            if (!await IsEnabledAsync(key, ct)) throw new EpmsProblemException(404, "feature_disabled");
        }
    }
}

namespace Epms.Kernel.Notifications
{
    /// <summary>The object a notification is about. The deep link and the title come from it, never from the caller (NTF-04, NTF-05).</summary>
    public sealed record NotificationObject(string Type, string Id, string? Action = null);

    /// <summary>
    /// One notification event for a set of recipients (M07). <paramref name="EventKey"/> is a catalogue key (e.g. <c>attestation.assigned</c>).
    /// Placeholders hold plain values (escaped when rendered). The dedup key makes retries harmless (SDC-07): the same key raises once per recipient.
    /// </summary>
    public sealed record NotificationRequest(string EventKey, IReadOnlyList<Guid> RecipientUserIds, NotificationObject? Object = null,
        IReadOnlyDictionary<string, string>? Placeholders = null, string? DedupKey = null);

    /// <summary>Raise a notification inside the caller's transaction; delivery happens after commit (a rollback sends nothing).</summary>
    public interface INotifier
    {
        Task RaiseAsync(NotificationRequest request, CancellationToken ct = default);
    }

    internal sealed class LogNotifier(ILogger<LogNotifier> logger) : INotifier
    {
        public Task RaiseAsync(NotificationRequest request, CancellationToken ct = default)
        {
            // Titles and links only — never content (SDC-13). No PII in logs (SDC-22): count recipients only.
            logger.LogInformation("Notification {EventKey} raised for {Count} recipients", request.EventKey, request.RecipientUserIds.Count);
            return Task.CompletedTask;
        }
    }
}

namespace Epms.Kernel.Ai
{
    public sealed record AiRequest(string Purpose, string Prompt, IReadOnlyList<string>? ContextDocumentIds = null);
    public sealed record AiResponse(string Text, string Model, IReadOnlyList<string> Citations);

    /// <summary>The only path to any LLM or embedding model (SDC-15). Off until M22 and the tenant flag.</summary>
    public interface IAiGateway
    {
        Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken ct = default);
        Task<float[]> EmbedAsync(string text, CancellationToken ct = default);
    }

    internal sealed class DisabledAiGateway : IAiGateway
    {
        public Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken ct = default) =>
            throw new EpmsProblemException(404, "feature_disabled");

        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default) =>
            throw new EpmsProblemException(404, "feature_disabled");
    }
}
