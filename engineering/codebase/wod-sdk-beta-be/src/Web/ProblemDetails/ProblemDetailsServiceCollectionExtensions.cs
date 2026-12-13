using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace WoD.Sdk.Beta.Be.Web.ProblemDetails;

/// <summary>Provides ProblemDetails registration enriched with <c>traceId</c>, <c>requestId</c>, and a status-derived <c>code</c>.</summary>
public static class ProblemDetailsServiceCollectionExtensions
{
    /// <summary>Adds trace-aware ProblemDetails without the HTTP boundary; superseded by <c>AddHttpProblemDetails</c>, which <c>AddApiDefaults</c> calls.</summary>
    /// <param name="services">The service collection to configure.</param>
    [Obsolete("Use AddHttpProblemDetails: it is the one error pipeline (bad requests answer 4xx, error statuses carry problem bodies).")]
    public static IServiceCollection AddTraceAwareProblemDetails(this IServiceCollection services) => services.AddTraceAwareProblemDetailsCore();

    /// <summary>Adds ProblemDetails with <c>traceId</c>/<c>requestId</c> enrichment and a <c>code</c> backfilled from the status for framework errors.</summary>
    /// <param name="services">The service collection to configure.</param>
    internal static IServiceCollection AddTraceAwareProblemDetailsCore(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddProblemDetails(options =>
        {
            options.CustomizeProblemDetails = ctx =>
            {
                ctx.ProblemDetails.Extensions["traceId"] = HttpProblemDetailsResponse.TraceIdOf(ctx.HttpContext);
                ctx.ProblemDetails.Type ??= "about:blank";
                ctx.ProblemDetails.Title ??= ReasonPhrases.GetReasonPhrase(ctx.ProblemDetails.Status ?? ctx.HttpContext.Response.StatusCode);
                ctx.ProblemDetails.Instance ??= ctx.HttpContext.Request.Path;

                ctx.ProblemDetails.Extensions["requestId"] = ctx.HttpContext.TraceIdentifier;

                BackfillCodeFromStatus(ctx.ProblemDetails);
            };
        });

        return services;
    }

    private static void BackfillCodeFromStatus(Microsoft.AspNetCore.Mvc.ProblemDetails problemDetails)
    {
        if (problemDetails.Extensions.ContainsKey("code"))
        {
            return;
        }

        problemDetails.Extensions["code"] = ProblemCodes.ForStatus(problemDetails.Status ?? 0);
    }
}
