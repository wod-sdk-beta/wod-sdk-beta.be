using WoD.Sdk.Beta.Be.Media.Tabular;

namespace WoD.Sdk.Beta.Be.Media.Csv;

/// <summary>
/// Forwards reads of a CSV text and refuses it as soon as one record holds more than a column limit, counting unquoted delimiters as the
/// characters pass, so CsvHelper never builds a record of millions of fields. Nothing is buffered.
/// </summary>
/// <param name="inner">The reader to forward.</param>
/// <param name="maxColumns">The most columns a record may hold.</param>
/// <param name="delimiter">The field delimiter CsvHelper splits on.</param>
/// <param name="quote">The quote CsvHelper opens a field with.</param>
internal sealed class CsvColumnLimitReader(TextReader inner, int maxColumns, char delimiter, char quote) : TextReader
{
    private State _state = State.FieldStart;
    private int _delimiters;

    private enum State
    {
        FieldStart,
        Unquoted,
        Quoted,
        QuoteInQuoted,
    }

    public override int Peek() => inner.Peek();

    public override int Read()
    {
        var next = inner.Read();
        if (next >= 0)
            Step((char)next);

        return next;
    }

    public override int Read(char[] buffer, int index, int count) => Scan(buffer, index, inner.Read(buffer, index, count));

    public override int Read(Span<char> buffer)
    {
        var read = inner.Read(buffer);
        foreach (var next in buffer[..read])
            Step(next);

        return read;
    }

    public override async Task<int> ReadAsync(char[] buffer, int index, int count)
        => Scan(buffer, index, await inner.ReadAsync(buffer, index, count));

    public override async ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        => Scan(buffer, await inner.ReadAsync(buffer, cancellationToken));

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            inner.Dispose();

        base.Dispose(disposing);
    }

    private int Scan(Memory<char> buffer, int read)
    {
        foreach (var next in buffer.Span[..read])
            Step(next);

        return read;
    }

    private int Scan(char[] buffer, int index, int read)
    {
        foreach (var next in buffer.AsSpan(index, read))
            Step(next);

        return read;
    }

    /// <summary>Moves the quote state by one character; a quote opens a field only at its start, and a doubled quote inside one is an escape.</summary>
    private void Step(char next)
    {
        if (_state == State.Quoted)
        {
            if (next == quote)
                _state = State.QuoteInQuoted;

            return;
        }

        if (next == quote && _state is State.FieldStart or State.QuoteInQuoted)
        {
            _state = State.Quoted;
            return;
        }

        if (next == delimiter)
        {
            if (++_delimiters >= maxColumns)
                throw TabularInput.TooLarge($"A row holds more than the {maxColumns}-column limit.");

            _state = State.FieldStart;
        }
        else if (next is '\r' or '\n')
        {
            _delimiters = 0;
            _state = State.FieldStart;
        }
        else
        {
            _state = State.Unquoted;
        }
    }
}
