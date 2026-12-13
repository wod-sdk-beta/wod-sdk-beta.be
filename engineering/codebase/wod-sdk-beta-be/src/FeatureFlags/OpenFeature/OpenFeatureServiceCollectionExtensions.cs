using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenFeature;
using OpenFeature.DependencyInjection;
using WoD.Sdk.Beta.Be.FeatureFlags.Core;

namespace WoD.Sdk.Beta.Be.FeatureFlags.OpenFeature;

/// <summary>
/// Registers OpenFeature — the vendor-neutral seam that vendor SDKs (LaunchDarkly, ConfigCat, GrowthBook, Unleash, …)
/// implement as providers — and, through <see cref="AddOpenFeatureFlags"/>, serves <see cref="IFeatureFlags"/> from it.
/// </summary>
public static class OpenFeatureServiceCollectionExtensions
{
    /// <summary>
    /// Registers OpenFeature through its own dependency-injection package and serves <see cref="IFeatureFlags"/> over an
    /// <see cref="IFeatureClient"/>, so <c>RequireFeatures</c>, the mediator feature gate and every <see cref="IFeatureFlags"/>
    /// consumer read the OpenFeature provider. The provider is set when the host starts (the hosted lifecycle service is
    /// added) and shut down when it stops. OpenFeature wins over <see cref="FeatureManagementServiceCollectionExtensions.AddFeatureFlags"/>
    /// whichever is called first: there is one <see cref="IFeatureFlags"/> per host.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">Configures OpenFeature: <c>AddProvider</c>, <c>AddInMemoryProvider</c>, <c>AddContext</c>, hooks, domains.</param>
    /// <returns>The same <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddOpenFeatureFlags(this IServiceCollection services, Action<OpenFeatureBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddOpenFeature(builder =>
        {
            builder.AddHostedFeatureLifecycle();
            configure(builder);
        });
        services.AddOpenFeatureClient();
        services.Replace(ServiceDescriptor.Scoped<IFeatureFlags>(provider => new OpenFeatureFeatureFlags(provider.GetRequiredService<IFeatureClient>())));
        return services;
    }

    /// <summary>Registers an OpenFeature <see cref="IFeatureClient"/> resolved from the global API instance.</summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="clientName">Optional named client (for scoping to a provider domain); default the unnamed client.</param>
    /// <returns>The same <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddOpenFeatureClient(this IServiceCollection services, string? clientName = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IFeatureClient>(_ =>
            clientName is null ? Api.Instance.GetClient() : Api.Instance.GetClient(clientName));

        return services;
    }
}
