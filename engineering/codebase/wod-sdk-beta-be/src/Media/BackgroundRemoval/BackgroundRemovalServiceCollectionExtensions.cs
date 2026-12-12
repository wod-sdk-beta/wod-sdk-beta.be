using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Media.Errors;

namespace WoD.Sdk.Beta.Be.Media.BackgroundRemoval;

/// <summary>Registers the optional private worker adapter without model or asset persistence.</summary>
public static class BackgroundRemovalServiceCollectionExtensions
{
    /// <summary>Registers a non-redirecting worker client with host-supplied configuration; a worker fault maps to an error response through <see cref="MediaExceptionMappingRule"/>.</summary>
    public static IServiceCollection AddBackgroundRemoval(this IServiceCollection services, Action<BackgroundRemovalOptions>? configure = null)
    {
        services.AddOptions<BackgroundRemovalOptions>().Configure(o => configure?.Invoke(o));
        services.AddHttpClient<IBackgroundRemovalService, HttpBackgroundRemovalService>(c => c.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IExceptionMappingRule, MediaExceptionMappingRule>());
        return services;
    }
}
