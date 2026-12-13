using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Idempotency;

namespace WoD.Sdk.Beta.Be.Mediator.Idempotency;

/// <summary>Registration helper.</summary>
public static class IdempotencyBehaviorServiceCollectionExtensions
{
    /// <summary>Register idempotency pipeline behavior with the in-memory store (single-instance).</summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">Optional replay lifetime and in-memory lease.</param>
    public static IServiceCollection AddMediatorDeduplicatingInterceptor(this IServiceCollection services, Action<IdempotencyOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddIdempotencyStore(configure);
        return services.AddMediatorInterceptor(typeof(DeduplicatingInterceptor<,>));
    }
}
