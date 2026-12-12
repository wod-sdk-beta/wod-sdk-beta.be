using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Messaging.Transport;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability;

/// <summary>DI registration for dead-letter administration.</summary>
public static class DeadLetterAdminServiceCollectionExtensions
{
    /// <summary>
    /// Register <see cref="IDeadLetterAdmin"/> over whatever <see cref="IDeadLetterRepository"/> is registered — browse,
    /// peek, redrive, quarantine, release, purge. Purely additive: nothing on the consume path changes, and the admin
    /// does nothing until something calls it.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Optional overrides — chiefly <see cref="DeadLetterAdminOptions.MaxRedrives"/>.</param>
    /// <remarks>
    ///   - call in any order relative to the transport — the store is resolved on first use
    ///   - on a broker host, pair it with <c>AddEfDeadLetterStore&lt;TContext&gt;()</c> (or another <see cref="IDurableDeadLetterRepository"/>): without one the host refuses to start, because a broker settles into its own dead-letter queue, which the admin cannot read
    ///   - on the in-memory transport, for cross-source browse, by-id lookup and purge, pair it with <see cref="AddInMemoryDeadLetterQueryStore"/>
    /// </remarks>
    public static IServiceCollection AddDeadLetterAdmin(this IServiceCollection services, Action<DeadLetterAdminOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new DeadLetterAdminOptions();
        configure?.Invoke(options);
        services.TryAddSingleton(options);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IDeadLetterAdmin, DeadLetterAdmin>();
        services.AddMessagingRequirement(new DeadLetterAdminRequirement());
        return services;
    }

    /// <summary>
    /// Replace the dead-letter store with the in-memory <see cref="IDeadLetterQueryRepository"/> — same behaviour as the
    /// default in-memory store plus cross-source browse, by-id lookup, in-place update and delete.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <remarks>
    ///   - replaces the EF dead-letter store too (the last call wins), and a broker then settles into its own dead-letter queue again, so call it only where the process is the dead-letter terminus
    ///   - not durable: a broker host with the admin and only this store refuses to start
    ///   - state is process-local and does not survive a restart
    /// </remarks>
    public static IServiceCollection AddInMemoryDeadLetterQueryStore(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IDeadLetterRepository, InMemoryDeadLetterQueryRepository>());
        return services;
    }
}
