using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StackExchange.Redis;
using WoD.Sdk.Beta.Be.Foundation.Options;

namespace WoD.Sdk.Beta.Be.Idempotency.Redis;

/// <summary>Registers the Redis idempotency store.</summary>
public static class RedisIdempotencyServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="RedisIdempotencyRepository"/> as the durable store: atomic across hosts, with in-progress keys
    /// expiring after their lease. It uses a registered <c>IConnectionMultiplexer</c>, else connects with
    /// <see cref="RedisIdempotencyOptions.ConnectionString"/>. Options come from <paramref name="configure"/>, then the host
    /// section <c>Idempotency:Redis</c>.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">Connection, key prefix, lease and serializer settings.</param>
    public static IServiceCollection AddRedisIdempotencyRepository(this IServiceCollection services, Action<RedisIdempotencyOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleOptions(
            RedisIdempotencyOptions.SectionName,
            configure,
            builder => builder
                .Validate(o => o.PendingLease > TimeSpan.Zero, "RedisIdempotencyOptions.PendingLease must be positive.")
                .Validate(o => !string.IsNullOrWhiteSpace(o.KeyPrefix), "RedisIdempotencyOptions.KeyPrefix must not be empty."));
        services.TryAddSingleton<IConnectionMultiplexer>(serviceProvider =>
            ConnectionMultiplexer.Connect(serviceProvider.GetRequiredService<RedisIdempotencyOptions>().ConnectionString
                ?? throw new InvalidOperationException("Redis idempotency needs RedisIdempotencyOptions.ConnectionString or a registered IConnectionMultiplexer.")));
        services.RemoveAll<IIdempotencyRepository>();
        services.AddSingleton<RedisIdempotencyRepository>();
        services.AddSingleton<IIdempotencyRepository>(serviceProvider => serviceProvider.GetRequiredService<RedisIdempotencyRepository>());
        return services;
    }
}
