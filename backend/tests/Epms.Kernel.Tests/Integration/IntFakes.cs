using System.Collections.Concurrent;
using System.Net;
using Epms.Modules.Int.Application;
using Epms.Modules.Int.Domain;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M20 outbound stand-in: every integration HTTP call lands here instead of the network. Hosts resolve to a public test address unless mapped
/// (e.g. to 10.0.0.5 to exercise the SSRF guard), and each host answers with a programmable responder (default 200).
/// </summary>
public sealed class FakeOutbound : IOutboundHandlerFactory, IDnsResolver
{
    public sealed record Request(string Method, string Url, string Body, IReadOnlyDictionary<string, string> Headers, DateTimeOffset At);

    private readonly ConcurrentQueue<Request> _requests = new();
    public IReadOnlyList<Request> Requests => [.. _requests];
    public ConcurrentDictionary<string, IPAddress[]> Dns { get; } = new(StringComparer.OrdinalIgnoreCase);
    public ConcurrentDictionary<string, Func<Request, HttpResponseMessage>> Responders { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<Request> To(string host) => [.. _requests.Where(r => new Uri(r.Url).Host.Equals(host, StringComparison.OrdinalIgnoreCase))];

    public HttpMessageHandler Create(OutboundPolicy policy) => new Handler(this);

    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) =>
        Task.FromResult(Dns.TryGetValue(host, out var a) ? a : [IPAddress.Parse("93.184.216.34")]);

    private sealed class Handler(FakeOutbound owner) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            var headers = request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
                .ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
            var r = new Request(request.Method.Method, request.RequestUri!.ToString(), body, headers, DateTimeOffset.UtcNow);
            owner._requests.Enqueue(r);
            return owner.Responders.TryGetValue(request.RequestUri.Host, out var f) ? f(r) : new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
