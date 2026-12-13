using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace WoD.Sdk.Beta.Be.Tenancy.Core;

/// <summary>Defines behavior that resolves the tenant id for an incoming request.</summary>
public interface ITenantIdService
{
    /// <summary>Resolves the tenant from the request: the winning id, its source and whether the sources disagree.</summary>
    /// <param name="httpContext">The current request.</param>
    /// <returns>The resolution; <see cref="TenantResolution.None"/> when no enabled source names a tenant.</returns>
    ValueTask<TenantResolution> ResolveAsync(HttpContext httpContext);
}
