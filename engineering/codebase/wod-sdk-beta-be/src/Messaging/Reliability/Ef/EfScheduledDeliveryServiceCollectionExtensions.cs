using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WoD.Sdk.Beta.Be.Foundation.Options;
using WoD.Sdk.Beta.Be.Jobs.Core;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

/// <summary>DI registration for the EF-backed scheduled-message store and its relay.</summary>
public static class EfScheduledDeliveryServiceCollectionExtensions
{
    /// <summary>
    /// Replace the transport's <see cref="IDelayedDeliveryService"/> with the EF scheduled-message store over <typeparamref name="TContext"/>, and relay due rows with a periodic job.
    /// The context must map <see cref="ScheduledMessageEntity"/> (call <c>modelBuilder.ApplyScheduledMessageModel()</c>) and the <c>scheduled_messages</c> table must exist.
    /// A second call for the same <typeparamref name="TContext"/> does nothing (the first call's options win).
    /// </summary>
    /// <typeparam name="TContext">The application's DbContext.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Optional relay options (poll interval, batch size, park rule).</param>
    public static IServiceCollection AddEfScheduledDelivery<TContext>(this IServiceCollection services, Action<ScheduledDeliveryOptions>? configure = null)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(IScheduledMessageRelay) && descriptor.ImplementationType == typeof(ScheduledMessageRelay<TContext>)))
            return services; // already registered for this context type: the first call's options win

        services.AddValidatedOptions<ScheduledDeliveryOptions>(
            configure,
            builder => builder
                .Validate(options => options.PollInterval > TimeSpan.Zero, "ScheduledDeliveryOptions.PollInterval must be positive.")
                .Validate(options => options.BatchSize > 0, "ScheduledDeliveryOptions.BatchSize must be positive.")
                .Validate(options => options.MaxRelayAttempts > 0, "ScheduledDeliveryOptions.MaxRelayAttempts must be positive.")
                .Validate(options => options.MinAgeBeforePark >= TimeSpan.Zero, "ScheduledDeliveryOptions.MinAgeBeforePark must not be negative.")
                .Validate(options => options.RetryBaseDelay > TimeSpan.Zero, "ScheduledDeliveryOptions.RetryBaseDelay must be positive.")
                .Validate(options => options.RetryMaxDelay >= options.RetryBaseDelay, "ScheduledDeliveryOptions.RetryMaxDelay must be at least RetryBaseDelay.")
                .Validate(options => options.SettleTimeout > TimeSpan.Zero, "ScheduledDeliveryOptions.SettleTimeout must be positive."));

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<StoredEnvelopeCodec>();
        services.Replace(ServiceDescriptor.Singleton<IDelayedDeliveryService, EfScheduledDeliveryService<TContext>>()); // the transports TryAdd theirs, so the store wins in any call order
        services.TryAddScoped<IScheduledMessageRelay, ScheduledMessageRelay<TContext>>();
        services.AddPeriodicJob<IScheduledMessageRelay>(
            $"scheduled-delivery-relay:{typeof(TContext).Name}",
            async (relay, cancellationToken) => await relay.RelayDueAsync(cancellationToken),
            (job, provider) => job.Interval = provider.GetRequiredService<ScheduledDeliveryOptions>().PollInterval);
        return services;
    }
}
