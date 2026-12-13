using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Foundation.Configuration;
using WoD.Sdk.Beta.Be.Foundation.Options;
using WoD.Sdk.Beta.Be.Web.DataProtection.Postgres;

namespace WoD.Sdk.Beta.Be.Web.DataProtection;

/// <summary>Provides registration for a persistent Data Protection key ring.</summary>
public static class DataProtectionServiceCollectionExtensions
{
    /// <summary>Registers Data Protection with a stable application name and a key ring stored on disk, or in PostgreSQL when <c>AddPostgresDataProtectionKeys</c> is registered.</summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">Sets the application name and key directory.</param>
    /// <remarks>
    ///   - outside a local run, deployed dev included, startup fails without a key store: ephemeral keys void every cookie on restart
    ///   - the key store is the key directory, or the PostgreSQL table of <c>AddPostgresDataProtectionKeys</c>, which needs no directory
    ///   - a host that sets both a key directory and the PostgreSQL store fails at startup: register one key store
    ///   - authentication cookies, antiforgery tokens and guest capabilities stay valid across container replacement
    ///   - the key ring is stored unencrypted; restrict access to the volume or the table
    /// </remarks>
    public static IServiceCollection AddPersistentDataProtection(
        this IServiceCollection services,
        Action<PersistentDataProtectionOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddValidatedOptions(
            configure,
            static builder => builder
                .Validate(static options => !string.IsNullOrWhiteSpace(options.ApplicationName), "DataProtection: ApplicationName is required.")
                .Validate<IServiceProvider>(
                    static (options, provider) =>
                        !string.IsNullOrWhiteSpace(options.KeyDirectory) || PostgresKeyStoreMarker.IsRegistered(provider) || LocalRunExtensions.IsLocalRun(provider),
                    "DataProtection: KeyDirectory is required outside a local run unless AddPostgresDataProtectionKeys registered a key store.")
                .Validate<IServiceProvider>(
                    static (options, provider) => string.IsNullOrWhiteSpace(options.KeyDirectory) || !PostgresKeyStoreMarker.IsRegistered(provider),
                    "DataProtection: register one key store, a KeyDirectory or AddPostgresDataProtectionKeys, not both."));
        services.AddDataProtection();
        services.AddOptions<DataProtectionOptions>()
            .Configure<PersistentDataProtectionOptions>(static (protection, options) =>
                protection.ApplicationDiscriminator = options.ApplicationName);
        services.AddOptions<KeyManagementOptions>()
            .Configure<PersistentDataProtectionOptions, ILoggerFactory>(static (keys, options, loggers) =>
            {
                if (!string.IsNullOrWhiteSpace(options.KeyDirectory))
                    keys.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(options.KeyDirectory), loggers);
            });
        return services;
    }
}
