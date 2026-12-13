namespace WoD.Sdk.Beta.Be.Web.DataProtection.Postgres;

/// <summary>Holds options for the PostgreSQL Data Protection key store registered by <see cref="PostgresDataProtectionKeysServiceCollectionExtensions.AddPostgresDataProtectionKeys"/>.</summary>
/// <remarks>Set in code with <c>AddPostgresDataProtectionKeys(o => …)</c> or in the host section <c>DataProtection:Postgres</c>, which is applied last.</remarks>
public sealed record PostgresDataProtectionKeysOptions
{
    /// <summary>The host configuration section.</summary>
    public const string SectionName = "DataProtection:Postgres";

    /// <summary>Gets or sets the connection string of the database that holds the key table. Required.</summary>
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>Gets or sets the schema the key store's migration set owns; a lowercase identifier. Defaults to <c>data_protection</c>.</summary>
    /// <remarks>Two applications sharing one database each set their own schema: the set claims its schema for one owner instance.</remarks>
    public string Schema { get; set; } = PostgresDataProtectionKeysConstants.DefaultSchema;

    /// <summary>Gets or sets the key table; a lowercase identifier. Defaults to <c>data_protection_keys</c>.</summary>
    /// <remarks>
    ///   - fixed once the set is applied: a new name changes the migration's checksum, so it needs a new schema
    ///   - only the default name applies through <c>wod-migrate</c> reading the SDK assembly; any name applies through the image's own <c>app migrate</c>
    /// </remarks>
    public string TableName { get; set; } = PostgresDataProtectionKeysConstants.DefaultTableName;
}
