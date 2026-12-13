using System.Globalization;
using System.Text;

namespace WoD.Sdk.Beta.Be.Data.Dapper.Repositories;

/// <summary>Splits a range insert into multi-row <c>INSERT … VALUES (…), (…)</c> statements that stay under the row and bound-parameter limits.</summary>
/// <remarks>
///   - a statement carries at most <see cref="MaxRowsPerStatement"/> rows and at most <see cref="MaxParametersPerStatement"/> parameters
///   - the parameters of one statement are named <c>@p{row}_{column}</c>, the row counted from the statement's first row
/// </remarks>
internal static class DapperInsertBatcher
{
    /// <summary>The most rows one statement inserts; SQL Server caps a <c>VALUES</c> list at this many.</summary>
    internal const int MaxRowsPerStatement = 1000;

    /// <summary>The most bound parameters one statement carries; the PostgreSQL wire protocol counts them in 16 bits.</summary>
    internal const int MaxParametersPerStatement = 65_535;

    /// <summary>Lists the statements a range of <paramref name="rowCount"/> rows of <paramref name="columnCount"/> columns needs, in order.</summary>
    /// <param name="rowCount">How many rows are inserted.</param>
    /// <param name="columnCount">How many parameters each row binds.</param>
    /// <returns>Each statement's first row and row count; the counts add up to <paramref name="rowCount"/>.</returns>
    public static IEnumerable<(int Offset, int Count)> Chunk(int rowCount, int columnCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rowCount);
        ArgumentOutOfRangeException.ThrowIfNegative(columnCount);
        return ChunkIterator(rowCount, Math.Clamp(MaxParametersPerStatement / Math.Max(columnCount, 1), 1, MaxRowsPerStatement));
    }

    /// <summary>Names the parameter that carries one column of one row of a statement, without the <c>@</c>.</summary>
    /// <param name="row">The row, counted from the statement's first row.</param>
    /// <param name="column">The column, counted from the first inserted column.</param>
    public static string ParameterName(int row, int column) => string.Create(CultureInfo.InvariantCulture, $"p{row}_{column}");

    /// <summary>Builds the <c>VALUES</c> rows of one statement: <c>(@p0_0, @p0_1), (@p1_0, @p1_1)</c>.</summary>
    /// <param name="rowCount">How many rows the statement inserts.</param>
    /// <param name="columnCount">How many parameters each row binds.</param>
    public static string ValueRows(int rowCount, int columnCount)
    {
        var builder = new StringBuilder();
        for (var row = 0; row < rowCount; row++)
        {
            builder.Append(row == 0 ? "(" : ", (");
            for (var column = 0; column < columnCount; column++)
            {
                if (column > 0)
                    builder.Append(", ");
                builder.Append('@').Append(ParameterName(row, column));
            }

            builder.Append(')');
        }

        return builder.ToString();
    }

    private static IEnumerable<(int Offset, int Count)> ChunkIterator(int rowCount, int rowsPerStatement)
    {
        for (var offset = 0; offset < rowCount; offset += rowsPerStatement)
            yield return (offset, Math.Min(rowsPerStatement, rowCount - offset));
    }
}
