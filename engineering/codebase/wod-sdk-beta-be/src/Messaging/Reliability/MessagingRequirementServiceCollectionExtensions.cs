using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability;

/// <summary>DI registration for the startup check of opted-in messaging features.</summary>
internal static class MessagingRequirementServiceCollectionExtensions
{
    /// <summary>Add one requirement and the check that runs it, unless a requirement of the same type and key is already registered.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="requirement">The requirement to check at host start.</param>
    public static IServiceCollection AddMessagingRequirement(this IServiceCollection services, MessagingRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(requirement);

        var known = services.Any(descriptor => descriptor.ServiceType == typeof(MessagingRequirement)
            && descriptor.ImplementationInstance is MessagingRequirement existing
            && existing.GetType() == requirement.GetType()
            && existing.Key == requirement.Key);
        if (!known)
            services.AddSingleton(requirement);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, MessagingRequirementCheck>());
        return services;
    }
}
