using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Web.ExceptionHandling.Factories;

namespace WoD.Sdk.Beta.Be.Tenancy.Core;

/// <summary>
/// Resolves the tenant for each request and publishes it to the ambient <see cref="ISettableTenantContext"/>.
/// A request whose sources disagree with the authenticated claim answers 403 (<c>tenant_mismatch</c>); a tenant the
/// <see cref="ITenantRepository"/> does not know answers 404 (<c>tenant_unknown</c>). Neither reaches the pipeline.
/// </summary>
public sealed class TenantResolutionMiddleware
{
    private const string MismatchCode = "tenant_mismatch";
    private const string UnknownCode = "tenant_unknown";

    private readonly RequestDelegate _next;

    /// <summary>Creates the middleware.</summary>
    /// <param name="next">The next middleware in the pipeline.</param>
    public TenantResolutionMiddleware(RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(next);
        _next = next;
    }

    /// <summary>Resolves and publishes the tenant, then invokes the rest of the pipeline.</summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="resolver">The tenant resolver.</param>
    /// <param name="tenantContext">The ambient tenant context to publish into.</param>
    /// <param name="tenantStore">The registry of known tenants; also enriches the tenant with metadata.</param>
    public async Task InvokeAsync(HttpContext httpContext, ITenantIdService resolver, ISettableTenantContext tenantContext, ITenantRepository tenantStore)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        tenantContext.Clear();
        try
        {
            var resolution = await resolver.ResolveAsync(httpContext);
            if (resolution.IsConflict)
            {
                await RejectAsync(httpContext, AppErrorType.Forbidden, MismatchCode);
                return;
            }

            if (resolution.TenantId is { } tenantId)
            {
                var tenant = await tenantStore.FindAsync(tenantId, httpContext.RequestAborted);
                if (tenant is null)
                {
                    await RejectAsync(httpContext, AppErrorType.NotFound, UnknownCode);
                    return;
                }

                tenantContext.Set(tenantId, tenant);
            }

            await _next(httpContext);
        }
        finally
        {
            tenantContext.Clear();
        }
    }

    private static Task RejectAsync(HttpContext httpContext, AppErrorType type, string code)
    {
        var problem = AppErrorProblemDetailsFactory.Resolve(httpContext).Create(AppError.Of(type, code), httpContext);
        httpContext.Response.StatusCode = problem.Status ?? StatusCodes.Status500InternalServerError;
        return httpContext.Response.WriteAsJsonAsync(
            problem, problem.GetType(), options: null, contentType: "application/problem+json", httpContext.RequestAborted);
    }
}
