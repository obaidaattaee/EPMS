using Microsoft.AspNetCore.Builder;

namespace Epms.Kernel.Api;

/// <summary>
/// Marks an endpoint as part of the public API (API-03) and names the OAuth scope a token needs to call it (M20). Tokens may call only
/// endpoints that carry a scope they hold (403 insufficient_scope); the endpoint's own permission checks still apply (SDC-05). Browser
/// sessions are unaffected.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = true)]
public sealed class ApiScopeAttribute(string scope) : Attribute
{
    public string Scope { get; } = scope;
}

public static class ApiScopeEndpointExtensions
{
    /// <summary>OpenAPI tag added to every public endpoint next to its module tag (the oasdiff breaking-change check covers it, SDC-21).</summary>
    public const string PublicTag = "public";

    /// <summary>Opens the endpoint to API tokens holding <paramref name="scope"/>; M20 lists it under the "public" OpenAPI tag.</summary>
    public static TBuilder RequireApiScope<TBuilder>(this TBuilder builder, string scope) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new ApiScopeAttribute(scope));
}
