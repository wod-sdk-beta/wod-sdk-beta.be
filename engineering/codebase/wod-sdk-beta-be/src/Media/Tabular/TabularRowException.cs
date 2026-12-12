namespace WoD.Sdk.Beta.Be.Media.Tabular;

/// <summary>Represents a tabular document refused: a cell that does not convert (with the row and column to fix), or a file over a limit.</summary>
public sealed class TabularRowException : Exception
{
    private const string RowInvalid = "tabular_row_invalid";

    /// <summary>Creates the exception for a cell.</summary>
    /// <param name="row">The row number as the document shows it, header included.</param>
    /// <param name="column">The column header.</param>
    /// <param name="message">What is wrong with the cell.</param>
    public TabularRowException(int row, string column, string message)
        : base($"Row {row}, column '{column}': {message}")
    {
        Row = row;
        Column = column;
        Reason = RowInvalid;
    }

    /// <summary>Creates the exception for a document refused as a whole, such as one over a limit.</summary>
    /// <param name="reason">A stable code, such as <c>tabular_too_large</c>.</param>
    /// <param name="message">The message.</param>
    public TabularRowException(string reason, string message)
        : base(message)
    {
        Column = string.Empty;
        Reason = reason;
    }

    /// <summary>Creates the exception for a document refused as a whole, with its cause.</summary>
    /// <param name="reason">A stable code, such as <c>tabular_unreadable</c>.</param>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public TabularRowException(string reason, string message, Exception innerException)
        : base(message, innerException)
    {
        Column = string.Empty;
        Reason = reason;
    }

    /// <summary>Creates the exception with a default message.</summary>
    public TabularRowException()
        : this(0, string.Empty, "The row is invalid.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public TabularRowException(string message)
        : base(message)
    {
        Column = string.Empty;
        Reason = RowInvalid;
    }

    /// <summary>Creates the exception with a message and a cause.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public TabularRowException(string message, Exception innerException)
        : base(message, innerException)
    {
        Column = string.Empty;
        Reason = RowInvalid;
    }

    /// <summary>Gets the stable reason code: <c>tabular_row_invalid</c>, <c>tabular_too_large</c>, <c>tabular_unreadable</c>, <c>tabular_worksheet_missing</c> or <c>tabular_csv_invalid</c>.</summary>
    public string Reason { get; }

    /// <summary>Gets the row number as the document shows it.</summary>
    public int Row { get; }

    /// <summary>Gets the column header.</summary>
    public string Column { get; }
}
