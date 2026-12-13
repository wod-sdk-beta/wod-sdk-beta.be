using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace WoD.Sdk.Beta.Be.Web.DataProtection.Postgres;

/// <summary>Keeps the Data Protection key ring in a PostgreSQL table, so every replica of an application shares one ring and a restart keeps every cookie.</summary>
/// <remarks>
///   - the key manager's contract is synchronous and it caches the ring, so the calls are synchronous Npgsql calls
///   - the XML is stored as the key manager gave it, unformatted and untrimmed, and read back with its whitespace
///   - the friendly name is unique: a repeated name is kept once, the first XML wins, so a retried store or an import run twice never fails or overwrites
///   - the table comes from the <c>data_protection_keys</c> migration set; the store never creates it
/// </remarks>
/// <param name="dataSource">The data source of the key store's database.</param>
/// <param name="options">The schema and table.</param>
/// <param name="logger">Receives the store events; key material is never logged.</param>
internal sealed partial class PostgresXmlRepository(NpgsqlDataSource dataSource, PostgresDataProtectionKeysOptions options, ILogger<PostgresXmlRepository> logger) : IXmlRepository
{
    // Schema and table are validated lowercase identifiers; quoting them keeps any other text out of the statement.
    private readonly string _selectSql = $"SELECT xml FROM \"{options.Schema}\".\"{options.TableName}\" ORDER BY id";

    private readonly string _insertSql =
        $"INSERT INTO \"{options.Schema}\".\"{options.TableName}\" (friendly_name, xml) VALUES (@friendly_name, @xml) ON CONFLICT (friendly_name) DO NOTHING";

    /// <inheritdoc />
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var command = dataSource.CreateCommand(_selectSql);
        using var reader = command.ExecuteReader();
        var elements = new List<XElement>();
        while (reader.Read())
            elements.Add(XElement.Parse(reader.GetString(0), LoadOptions.PreserveWhitespace));

        return elements;
    }

    /// <inheritdoc />
    public void StoreElement(XElement element, string? friendlyName)
    {
        ArgumentNullException.ThrowIfNull(element);

        // The name is unique and not null: an element offered without one gets a name of its own, so it is never lost to a clash.
        var name = string.IsNullOrWhiteSpace(friendlyName) ? $"unnamed-{Guid.NewGuid():N}" : friendlyName;
        using var command = dataSource.CreateCommand(_insertSql);
        command.Parameters.Add(new NpgsqlParameter<string>("friendly_name", NpgsqlDbType.Text) { TypedValue = name });
        command.Parameters.Add(new NpgsqlParameter<string>("xml", NpgsqlDbType.Text) { TypedValue = element.ToString(SaveOptions.DisableFormatting) });
        if (command.ExecuteNonQuery() == 0)
            LogAlreadyStored(logger, name);
        else
            LogStored(logger, name);
    }

    [LoggerMessage(EventId = 7113, Level = LogLevel.Information, Message = "Data Protection key {FriendlyName} stored in PostgreSQL")]
    private static partial void LogStored(ILogger logger, string friendlyName);

    [LoggerMessage(EventId = 7114, Level = LogLevel.Warning, Message = "Data Protection key {FriendlyName} was already stored in PostgreSQL; the first copy stays")]
    private static partial void LogAlreadyStored(ILogger logger, string friendlyName);
}
