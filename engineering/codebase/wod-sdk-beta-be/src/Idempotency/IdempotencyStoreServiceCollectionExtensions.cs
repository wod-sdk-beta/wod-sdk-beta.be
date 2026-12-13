using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WoD.Sdk.Beta.Be.Foundation.Options;

namespace WoD.Sdk.Beta.Be.Idempotency;

/// <summary>Registers the idempotency store port with its in-memory default.</summary>
public static class IdempotencyStoreServiceCollectionExtensions
{
    /// <summary>
    /// Registers the validated <see cref="IdempotencyOptions"/> and the in-memory <see cref="IIdempotencyRepository"/>
    /// (single instance) unless another store is already registered.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">Optional replay lifetime and in-memory lease.</param>
    public static IServiceCollection AddIdempotencyStore(this IServiceCollection services, Action<IdempotencyOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddValidatedOptions(
            configure,
            builder => builder
                .Validate(o => o.Ttl > TimeSpan.Zero, "IdempotencyOptions.Ttl must be positive.")
                .Validate(o => o.PendingLease > TimeSpan.Zero, "IdempotencyOptions.PendingLease must be positive."));
        services.TryAddSingleton<IIdempotencyRepository, InMemoryIdempotencyRepository>();
        return services;
    }
}
