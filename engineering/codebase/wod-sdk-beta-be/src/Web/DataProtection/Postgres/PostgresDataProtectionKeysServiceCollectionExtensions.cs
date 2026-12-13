using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.EntityFrameworkCore;
using WoD.Sdk.Beta.Be.Data.Migrations.Bespoke;
using WoD.Sdk.Beta.Be.Foundation.Options;

namespace WoD.Sdk.Beta.Be.Web.DataProtection.Postgres;

/// <summary>Registers a PostgreSQL table as the Data Protection key ring, with the migration set that creates it.</summary>
public static class PostgresDataProtectionKeysServiceCollectionExtensions
{
    /// <summary>Keep the key ring in <c>{Schema}.{TableName}</c>, shared by every replica and by a restart.</summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">Sets the connection string, schema and table; the host section <c>DataProtection:Postgres</c> is applied last.</param>
    /// <returns>The same <see cref="IServiceCollection"/> for chaining.</returns>
    /// <remarks>
    ///   - pair with <c>AddPersistentDataProtection</c> for the application name; it then needs no key directory
    ///   - the host's migrate run applies the set (<c>app migrate</c> on deploy); the store never creates its table
    ///   - keys are stored unencrypted unless the host sets <c>KeyManagementOptions.XmlEncryptor</c>; restrict access to the table
    ///   - the set owns <see cref="PostgresDataProtectionKeysOptions.Schema"/> and connects through <see cref="PostgresDataProtectionKeysOptions.ConnectionString"/>, unless a migrate run's key connects every set
    ///   - the connection string is validated when the host starts; describing the set (<c>app migrate sets</c>) needs none
    ///   - do not combine with a key directory: <c>AddPersistentDataProtection</c> refuses a host that registers both stores
    ///   - safe to call again: each call adds its <paramref name="configure"/>, the services register once
    /// </remarks>
    public static IServiceCollection AddPostgresDataProtectionKeys(
        this IServiceCollection services,
        Action<PostgresDataProtectionKeysOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddModuleOptions(
            PostgresDataProtectionKeysOptions.SectionName,
            configure,
            static builder => builder
                .Validate(static o => !string.IsNullOrWhiteSpace(o.ConnectionString), "PostgresDataProtectionKeysOptions.ConnectionString is required.")
                .Validate(static o => MigrationConstants.SchemaNamePattern().IsMatch(o.Schema), "PostgresDataProtectionKeysOptions.Schema must be a lowercase identifier (a-z, 0-9 and _, 63 characters at most).")
                .Validate(static o => MigrationConstants.IdentifierPattern().IsMatch(o.TableName), "PostgresDataProtectionKeysOptions.TableName must be a lowercase identifier (a-z, 0-9 and _, 63 characters at most)."));

        if (services.Any(static descriptor => descriptor.ServiceType == typeof(PostgresKeyStoreMarker) && !descriptor.IsKeyedService))
            return services;

        services.AddDataProtection();
        services.AddSingleton<PostgresKeyStoreMarker>();
        services.AddKeyedSingleton(PostgresDataProtectionKeysConstants.MigrationSetName, static (provider, _) =>
            NpgsqlDataSource.Create(provider.GetRequiredService<PostgresDataProtectionKeysOptions>().ConnectionString));
        services.AddKeyedSingleton<IDbConnectionFactory>(PostgresDataProtectionKeysConstants.MigrationSetName, static (provider, key) =>
            new DataSourceConnectionFactory(provider.GetRequiredKeyedService<NpgsqlDataSource>(key)));
        services.AddKeyedSingleton(PostgresDataProtectionKeysConstants.MigrationSetName, static (provider, _) =>
            new DatabaseSettings { ConnectionString = provider.GetRequiredService<PostgresDataProtectionKeysOptions>().ConnectionString });
        services.AddSingleton(static provider => new PostgresXmlRepository(
            provider.GetRequiredKeyedService<NpgsqlDataSource>(PostgresDataProtectionKeysConstants.MigrationSetName),
            provider.GetRequiredService<PostgresDataProtectionKeysOptions>(),
            provider.GetRequiredService<ILogger<PostgresXmlRepository>>()));
        services.AddOptions<KeyManagementOptions>()
            .Configure<PostgresXmlRepository>(static (keys, repository) => keys.XmlRepository = repository);

        // The set reads schema and table without validating the store's options, so describing it needs no connection string.
        services.AddDatabaseBespokeMigrationSet(
            PostgresDataProtectionKeysConstants.MigrationSetName,
            static provider => CreateBroker(ReadUnvalidated(provider).TableName),
            static migration =>
            {
                migration.SchemaOwner = PostgresDataProtectionKeysConstants.SchemaOwner;
                migration.Release = SdkRelease();
            });
        services.AddOptions<MigrationOptions>(PostgresDataProtectionKeysConstants.MigrationSetName)
            .Configure<IServiceProvider>(static (migration, provider) => migration.SchemaName = ReadUnvalidated(provider).Schema);
        return services;
    }

    /// <summary>Builds the set's source: the embedded scripts as written for the default table, else rewritten to the configured one.</summary>
    /// <param name="tableName">The configured table.</param>
    private static IMigrationBroker CreateBroker(string tableName)
    {
        var embedded = new EmbeddedResourceMigrationBroker(
            typeof(PostgresXmlRepository).Assembly, PostgresDataProtectionKeysConstants.MigrationResourcePrefix);
        return tableName == PostgresDataProtectionKeysConstants.DefaultTableName
            ? embedded
            : new PostgresDataProtectionKeysMigrationBroker(embedded, tableName);
    }

    /// <summary>Reads the SDK's release for the set, so a later release's contracts compare against it; null when the version does not parse.</summary>
    private static string? SdkRelease()
    {
        var text = MigrationRelease.TextOf(typeof(PostgresXmlRepository).Assembly);
        return MigrationRelease.TryParse(text, out _) ? text : null;
    }

    /// <summary>Fills the store's options through every configure and post-configure step, the host section included, without running its rules.</summary>
    /// <param name="provider">The root provider.</param>
    private static PostgresDataProtectionKeysOptions ReadUnvalidated(IServiceProvider provider)
    {
        var draft = new PostgresDataProtectionKeysOptions();
        foreach (var setup in provider.GetServices<IConfigureOptions<PostgresDataProtectionKeysOptions>>())
        {
            if (setup is IConfigureNamedOptions<PostgresDataProtectionKeysOptions> named)
                named.Configure(Microsoft.Extensions.Options.Options.DefaultName, draft);
            else
                setup.Configure(draft);
        }

        foreach (var setup in provider.GetServices<IPostConfigureOptions<PostgresDataProtectionKeysOptions>>())
            setup.PostConfigure(Microsoft.Extensions.Options.Options.DefaultName, draft);

        return draft;
    }
}
