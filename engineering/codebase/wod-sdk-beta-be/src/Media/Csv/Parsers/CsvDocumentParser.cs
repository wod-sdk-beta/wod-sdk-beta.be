using System.Globalization;
using System.Runtime.CompilerServices;
using CsvHelper;
using CsvHelper.Configuration;
using Microsoft.Extensions.Options;
using WoD.Sdk.Beta.Be.Media.Tabular;
using WoD.Sdk.Beta.Be.Media.Tabular.Parsers;

namespace WoD.Sdk.Beta.Be.Media.Csv.Parsers;

/// <summary>
/// Parses CSV streams into header-mapped records through CsvHelper with invariant culture, within the <see cref="TabularOptions"/> limits;
/// a refusal is a <see cref="TabularRowException"/>.
/// </summary>
/// <param name="options">Input limits; <c>Media:Tabular</c> reloads live.</param>
public sealed class CsvDocumentParser(IOptionsMonitor<TabularOptions> options) : ICsvParser, ITabularParser
{
    /// <inheritdoc />
    public TabularFormat Format => TabularFormat.Csv;

    /// <inheritdoc />
    public async IAsyncEnumerable<T> ReadAsync<T>(Stream source, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var limits = options.CurrentValue;
        var configuration = new CsvConfiguration(CultureInfo.InvariantCulture) { MaxFieldSize = limits.MaxFieldLength };
        using var reader = new CsvColumnLimitReader(
            new StreamReader(new LimitedReadStream(source, limits.MaxInputBytes), leaveOpen: true),
            limits.MaxColumns,
            configuration.Delimiter[0],
            configuration.Quote);
        using var csv = new CsvReader(reader, configuration, leaveOpen: true);
        await using var records = csv.GetRecordsAsync<T>(cancellationToken).GetAsyncEnumerator(cancellationToken);
        var rows = 1;
        while (true)
        {
            bool more;
            try
            {
                more = await records.MoveNextAsync();
            }
            catch (CsvHelperException exception)
            {
                throw Refusal(exception, csv.Parser.Row, limits);
            }

            if (!more)
                yield break;
            if (++rows > limits.MaxRows)
                throw TabularInput.TooLarge($"The CSV holds more than the {limits.MaxRows}-row limit.");
            if (csv.Parser.Count > limits.MaxColumns)
                throw TabularInput.TooLarge($"Row {csv.Parser.Row} holds {csv.Parser.Count} columns, over the {limits.MaxColumns}-column limit.");
            yield return records.Current;
        }
    }

    private static TabularRowException Refusal(CsvHelperException exception, int row, TabularOptions limits)
        => exception.InnerException as TabularRowException
            ?? (exception is MaxFieldSizeException
                ? TabularInput.TooLarge($"A field near row {row} is over the {limits.MaxFieldLength}-character limit.")
                : new TabularRowException("tabular_csv_invalid", $"The CSV could not be read at row {row}: {Describe(exception)}.", exception));

    private static string Describe(CsvHelperException exception) => exception switch
    {
        CsvHelper.TypeConversion.TypeConverterException => "a value does not convert to its column's type",
        HeaderValidationException => "a header is missing",
        CsvHelper.MissingFieldException => "a field is missing",
        BadDataException => "the data is malformed",
        _ => "the data is invalid",
    };
}
