namespace WoD.Sdk.Beta.Be.Web.DataProtection.Postgres;

/// <summary>Holds the fixed names of the PostgreSQL Data Protection key store: its migration set and defaults.</summary>
public static class PostgresDataProtectionKeysConstants
{
    /// <summary>The migration set that creates the key table; it also keys the store's data source and connection factory.</summary>
    public const string MigrationSetName = "data_protection_keys";

    /// <summary>The owner kind the set claims its schema as.</summary>
    public const string SchemaOwner = "module";

    /// <summary>The schema used when none is configured.</summary>
    public const string DefaultSchema = "data_protection";

    /// <summary>The key table used when none is configured; the embedded migration names it literally.</summary>
    public const string DefaultTableName = "data_protection_keys";

    /// <summary>The resource prefix of the set's embedded <c>NNN-name/{Apply,Rollback}.sql</c> folders.</summary>
    public const string MigrationResourcePrefix = "Web/DataProtection/Postgres/Migrations/";
}
