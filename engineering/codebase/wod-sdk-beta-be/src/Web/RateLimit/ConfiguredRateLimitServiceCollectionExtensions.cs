using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Tenancy.Core;
using WoD.Sdk.Beta.Be.Web.ExceptionHandling.Factories;

namespace WoD.Sdk.Beta.Be.Web.RateLimit;

/// <summary>Registers rate-limit policies declared in configuration, with problem-details rejections.</summary>
public static class ConfiguredRateLimitServiceCollectionExtensions
{
    /// <summary>
    /// Adds every policy of the <c>RateLimits</c> configuration section (and its optional global policy) to the rate
    /// limiter, and rejects with <c>429</c>, <c>Retry-After</c> and a problem-details body. Policies bind when the limiter
    /// is built, so configuration a test host adds after registration applies; a global policy naming no policy fails
    /// when the host starts. <c>AddApiDefaults</c> calls this already.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configuration">The host configuration.</param>
    /// <returns>The same <paramref name="services"/> for chaining.</returns>
    public static IServiceCollection AddConfiguredRateLimits(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<RateLimitSettings>()
            .Bind(configuration.GetSection(RateLimitSettings.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<RateLimitSettings>, GlobalPolicyValidator>());

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = RejectAsync;
        });

        services.AddOptions<RateLimiterOptions>().Configure<IOptions<RateLimitSettings>>((options, bound) =>
        {
            var settings = bound.Value;
            foreach (var (name, policy) in settings.Policies)
                options.AddPolicy(name, context => Partition(context, name, policy));
            if (settings.GlobalPolicy is { } globalName && settings.Policies.TryGetValue(globalName, out var global))
                options.ChainGlobalLimiter(PartitionedRateLimiter.Create<HttpContext, string>(context => Partition(context, globalName, global)));
        });
        return services;
    }

    private static readonly HashSet<string> Algorithms = new(["SlidingWindow", "FixedWindow", "TokenBucket", "Concurrency"], StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> PartitionKeys = new(["Ip", "User", "Tenant"], StringComparer.OrdinalIgnoreCase);

    private static RateLimitPartition<string> Partition(HttpContext context, string name, RateLimitPolicySettings policy)
    {
        var key = $"{name}:{PartitionKey(context, policy.PartitionBy)}";
        return policy.Algorithm.ToUpperInvariant() switch
        {
            "FIXEDWINDOW" => RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = policy.PermitLimit, Window = policy.Window, QueueLimit = policy.QueueLimit,
            }),
            "TOKENBUCKET" => RateLimitPartition.GetTokenBucketLimiter(key, _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = policy.PermitLimit, TokensPerPeriod = policy.PermitLimit, ReplenishmentPeriod = policy.Window, QueueLimit = policy.QueueLimit,
            }),
            "CONCURRENCY" => RateLimitPartition.GetConcurrencyLimiter(key, _ => new ConcurrencyLimiterOptions
            {
                PermitLimit = policy.PermitLimit, QueueLimit = policy.QueueLimit,
            }),
            _ => RateLimitPartition.GetSlidingWindowLimiter(key, _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = policy.PermitLimit, Window = policy.Window, SegmentsPerWindow = policy.SegmentsPerWindow, QueueLimit = policy.QueueLimit,
            }),
        };
    }

    private static string PartitionKey(HttpContext context, string partitionBy)
    {
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "anonymous";
        return partitionBy.ToUpperInvariant() switch
        {
            "USER" => context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? context.User.FindFirst("sub")?.Value ?? ip,
            "TENANT" => context.RequestServices.GetService<ITenantContext>()?.TenantId ?? ip,
            _ => ip,
        };
    }

    private static async ValueTask RejectAsync(OnRejectedContext rejected, CancellationToken cancellationToken)
    {
        var http = rejected.HttpContext;
        var metadata = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            metadata["retryAfter"] = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);

        var error = AppError.Of(AppErrorType.TooManyRequests, "Too many requests. Please try again later.", metadata);
        if (http.RequestServices.GetService<IAppErrorProblemDetailsFactory>() is { } problems)
        {
            var problem = problems.Create(error, http);
            http.Response.StatusCode = problem.Status ?? StatusCodes.Status429TooManyRequests;
            await http.Response.WriteAsJsonAsync(problem, problem.GetType(), options: null, contentType: "application/problem+json", cancellationToken);
            return;
        }

        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
    }

    /// <summary>Fails the start when the global policy names no configured policy.</summary>
    private sealed class GlobalPolicyValidator : IValidateOptions<RateLimitSettings>
    {
        public ValidateOptionsResult Validate(string? name, RateLimitSettings options) =>
            options.GlobalPolicy is { } global && !options.Policies.ContainsKey(global)
                ? ValidateOptionsResult.Fail($"RateLimits:GlobalPolicy '{global}' names no configured policy.")
                : FirstUnknown(options) is { } unknown
                    ? ValidateOptionsResult.Fail(unknown)
                    : ValidateOptionsResult.Success;

        private static string? FirstUnknown(RateLimitSettings options)
        {
            foreach (var (name, policy) in options.Policies)
            {
                if (!Algorithms.Contains(policy.Algorithm))
                    return $"RateLimits:Policies:{name}:Algorithm '{policy.Algorithm}' is not one of {string.Join(", ", Algorithms)}.";
                if (!PartitionKeys.Contains(policy.PartitionBy))
                    return $"RateLimits:Policies:{name}:PartitionBy '{policy.PartitionBy}' is not one of {string.Join(", ", PartitionKeys)}.";
            }

            return null;
        }
    }
}
