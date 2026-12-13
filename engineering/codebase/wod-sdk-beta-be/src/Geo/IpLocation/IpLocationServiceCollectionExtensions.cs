using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using WoD.Sdk.Beta.Be.Foundation.Options;
using WoD.Sdk.Beta.Be.Geo.IpLocation.BackgroundServices;
using WoD.Sdk.Beta.Be.Geo.IpLocation.Brokers;
using WoD.Sdk.Beta.Be.Geo.IpLocation.Services;

namespace WoD.Sdk.Beta.Be.Geo.IpLocation;

/// <summary>Provides registration for IP location over MaxMind DB files.</summary>
public static class IpLocationServiceCollectionExtensions
{
    // The largest value HttpClient.Timeout accepts; a larger one would throw when the named client is created.
    private static readonly TimeSpan MaxDownloadTimeout = TimeSpan.FromMilliseconds(int.MaxValue);

    /// <summary>Registers <see cref="IIpLocationBroker"/> over a provisioned MMDB file.</summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">Sets the database path and reload interval.</param>
    public static IServiceCollection AddMmdbIpLocation(
        this IServiceCollection services,
        Action<MmdbIpLocationOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddValidatedOptions(
            configure,
            static builder => builder
                .Validate(static options => !string.IsNullOrWhiteSpace(options.DatabasePath), "IpLocation: DatabasePath is required.")
                .Validate(static options => options.ReloadCheckInterval > TimeSpan.Zero, "IpLocation: ReloadCheckInterval must be positive."));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<MmdbIpLocationBroker>();
        services.TryAddSingleton<IIpLocationBroker>(static provider => provider.GetRequiredService<MmdbIpLocationBroker>());
        services.TryAddSingleton<IIpLocationReloader>(static provider => provider.GetRequiredService<MmdbIpLocationBroker>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, MmdbIpLocationWarmupService>());
        return services;
    }

    /// <summary>Registers <see cref="IIpLocationBroker"/> over the free DB-IP Lite database, downloaded monthly.</summary>
    /// <remarks>DB-IP Lite is licensed CC BY 4.0: show "IP Geolocation by DB-IP" linking to https://db-ip.com.</remarks>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">Sets the writable directory, edition, refresh interval and download timeout.</param>
    public static IServiceCollection AddDbIpLiteIpLocation(
        this IServiceCollection services,
        Action<DbIpLiteOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddValidatedOptions(
            configure,
            static builder => builder
                .Validate(static options => !string.IsNullOrWhiteSpace(options.DatabaseDirectory), "DbIpLite: DatabaseDirectory is required.")
                .Validate(static options => options.RefreshInterval > TimeSpan.Zero, "DbIpLite: RefreshInterval must be positive.")
                .Validate(static options => options.MaxDatabaseBytes > 0, "DbIpLite: MaxDatabaseBytes must be positive.")
                .Validate(static options => options.DownloadTimeout > TimeSpan.Zero && options.DownloadTimeout <= MaxDownloadTimeout, "DbIpLite: DownloadTimeout must be positive and at most 2147483647 milliseconds (the HttpClient limit); infinite is not allowed.")
                .Validate(static options => Enum.IsDefined(options.Edition), "DbIpLite: Edition must be defined."));
        services.AddOptions<MmdbIpLocationOptions>()
            .Configure<DbIpLiteOptions>(static (mmdb, dbIp) => mmdb.DatabasePath = DbIpLiteDownloadService.PathFor(dbIp));
        services.AddMmdbIpLocation();
        services.AddHttpClient(IpLocationConstants.DbIpLiteHttpClientName)
            .ConfigureHttpClient(static (provider, client) => client.Timeout = provider.GetRequiredService<DbIpLiteOptions>().DownloadTimeout);
        services.TryAddSingleton<DbIpLiteDownloadService>();
        services.AddHostedService<DbIpLiteDownloadBackgroundService>();
        return services;
    }
}
