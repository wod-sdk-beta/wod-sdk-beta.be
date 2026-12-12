using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;

namespace WoD.Sdk.Beta.Be.Web.RateLimit;

/// <summary>Provides conventional rate-limit policies; the default partitions per-IP with a sliding window of 100/min.</summary>
public static class RateLimitServiceCollectionExtensions
{
    /// <summary>Holds policy name applied to every endpoint by default.</summary>
    public const string DefaultPolicyName = "default";

    /// <summary>Adds a sliding-window per-IP rate limiter applied to every request (100 requests / 60 seconds by default) and the named <see cref="DefaultPolicyName"/> policy; it chains with any other global limiter.</summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">Optional limit, window and exempt paths.</param>
    public static IServiceCollection AddPerIpSlidingWindowRateLimit(this IServiceCollection services, Action<PerIpRateLimitOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var settings = new PerIpRateLimitOptions();
        configure?.Invoke(settings);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(settings.PermitLimit, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(settings.Window, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(settings.SegmentsPerWindow, 0);

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(DefaultPolicyName, context => Partition(context, settings));
            options.ChainGlobalLimiter(PartitionedRateLimiter.Create<HttpContext, string>(context => Partition(context, settings)));
        });

        return services;
    }

    /// <summary>Adds <paramref name="limiter"/> to the global limiter, chaining it after one already set so every limiter must grant.</summary>
    /// <param name="options">The rate limiter options.</param>
    /// <param name="limiter">The limiter to add.</param>
    internal static void ChainGlobalLimiter(this RateLimiterOptions options, PartitionedRateLimiter<HttpContext> limiter) =>
        options.GlobalLimiter = options.GlobalLimiter is null ? limiter : PartitionedRateLimiter.CreateChained(options.GlobalLimiter, limiter);

    private static RateLimitPartition<string> Partition(HttpContext context, PerIpRateLimitOptions settings)
    {
        foreach (var path in settings.ExemptPaths)
        {
            if (context.Request.Path.StartsWithSegments(path, StringComparison.OrdinalIgnoreCase))
                return RateLimitPartition.GetNoLimiter("exempt");
        }

        return RateLimitPartition.GetSlidingWindowLimiter(
            partitionKey: $"{DefaultPolicyName}:{context.Connection.RemoteIpAddress?.ToString() ?? "anonymous"}",
            factory: _ => new SlidingWindowRateLimiterOptions
            {
                Window = settings.Window,
                SegmentsPerWindow = settings.SegmentsPerWindow,
                PermitLimit = settings.PermitLimit,
                QueueLimit = 0,
            });
    }
}
