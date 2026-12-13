namespace WoD.Sdk.Beta.Be.Web.DataProtection.Postgres;

/// <summary>Marks a service collection that registered the PostgreSQL key store, so <c>AddPersistentDataProtection</c> can tell, in any registration order, that a key store exists.</summary>
internal sealed class PostgresKeyStoreMarker
{
    /// <summary>Tells whether <c>AddPostgresDataProtectionKeys</c> registered the store, without building it.</summary>
    /// <param name="provider">The root provider.</param>
    internal static bool IsRegistered(IServiceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return provider.GetService(typeof(PostgresKeyStoreMarker)) is not null;
    }
}
