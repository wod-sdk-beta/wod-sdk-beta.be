namespace WoD.Sdk.Beta.Be.Data.Migrations.Bespoke;

/// <summary>Represents an index a failed concurrent build left behind: queries ignore it, writes still maintain it, and <c>IF NOT EXISTS</c> skips it.</summary>
/// <param name="Schema">The schema holding the index.</param>
/// <param name="Name">The index name.</param>
/// <param name="Table">The table the index is on.</param>
public sealed record MigrationInvalidIndex(string Schema, string Name, string Table);
