using System.Net;
using Microsoft.AspNetCore.Http;

namespace WoD.Sdk.Beta.Be.Tenancy.Core;

/// <summary>
/// Provides tenant-id resolution through the providers enabled in
/// <see cref="TenancyConventionOptions"/> in the order claim → route → header → subdomain. The first non-empty
/// id wins; when the winner is the authenticated claim, any other enabled source carrying a different id
/// (compared ordinally) marks the resolution as a conflict.
/// </summary>
public sealed class TenantIdService : ITenantIdService
{
    private readonly TenancyConventionOptions _options;

    /// <summary>Creates the resolver from the tenancy options.</summary>
    /// <param name="options">The tenancy convention options.</param>
    public TenantIdService(TenancyConventionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    /// <inheritdoc />
    public ValueTask<TenantResolution> ResolveAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var found = new List<(TenantSource Source, string Id)>(4);
        if (_options.UseClaim) Collect(found, TenantSource.Claim, FromClaim(httpContext));
        if (_options.UseRoute) Collect(found, TenantSource.Route, FromRoute(httpContext));
        if (_options.UseHeader) Collect(found, TenantSource.Header, FromHeader(httpContext));
        if (_options.UseSubdomain) Collect(found, TenantSource.Subdomain, FromSubdomain(httpContext));

        if (found.Count == 0) return ValueTask.FromResult(TenantResolution.None);

        var winner = found[0];
        var conflict = winner.Source == TenantSource.Claim
            && found.Skip(1).Any(other => !string.Equals(other.Id, winner.Id, StringComparison.Ordinal));
        return ValueTask.FromResult(new TenantResolution(winner.Id, winner.Source, conflict));
    }

    private static void Collect(List<(TenantSource Source, string Id)> found, TenantSource source, string? id)
    {
        if (!string.IsNullOrWhiteSpace(id)) found.Add((source, id));
    }

    private string? FromHeader(HttpContext httpContext)
        => httpContext.Request.Headers.TryGetValue(_options.HeaderName, out var value) ? value.ToString() : null;

    private string? FromRoute(HttpContext httpContext)
        => httpContext.Request.RouteValues.TryGetValue(_options.RouteValueKey, out var value) ? value?.ToString() : null;

    private string? FromClaim(HttpContext httpContext)
        => httpContext.User.FindFirst(_options.ClaimType)?.Value;

    private string? FromSubdomain(HttpContext httpContext)
    {
        var host = httpContext.Request.Host.Host;
        if (string.IsNullOrEmpty(host) || IPAddress.TryParse(host, out _)) return null;

        var labels = host.Split('.');
        return labels.Length > _options.SubdomainBaseLabels ? labels[0] : null;
    }
}
