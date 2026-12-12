using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

/// <summary>DI registration for the EF-backed dead-letter store.</summary>
public static class EfDeadLetterStoreServiceCollectionExtensions
{
    /// <summary>
    /// Replace the dead-letter store with the EF store over <typeparamref name="TContext"/>, so the consume pipeline writes every dead letter into <c>dead_letter_messages</c> before it acknowledges the broker.
    /// The context must map <see cref="DeadLetterMessageEntity"/> (call <c>modelBuilder.ApplyDeadLetterModel()</c>) and the table must exist.
    /// A second call for the same <typeparamref name="TContext"/> does nothing.
    /// </summary>
    /// <typeparam name="TContext">The application's DbContext.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <remarks>
    ///   - one service per table: a message type has one endpoint per service, so a message id dies at one endpoint at most
    ///   - a later <c>AddInMemoryDeadLetterQueryStore()</c> replaces it again (the last call wins) and the broker's own dead-letter queue takes over
    /// </remarks>
    public static IServiceCollection AddEfDeadLetterStore<TContext>(this IServiceCollection services)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(IDeadLetterRepository) && descriptor.ImplementationType == typeof(EfDeadLetterRepository<TContext>)))
            return services;

        services.TryAddSingleton<StoredEnvelopeCodec>();
        services.Replace(ServiceDescriptor.Singleton<IDeadLetterRepository, EfDeadLetterRepository<TContext>>());
        return services;
    }
}
