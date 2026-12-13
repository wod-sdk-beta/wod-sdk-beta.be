using MaxMind.Db;

namespace WoD.Sdk.Beta.Be.Geo.IpLocation.Brokers;

/// <summary>Holds one memory-mode MaxMind <see cref="MaxMind.Db.Reader"/> and disposes it when the last reference is released.</summary>
/// <remarks>
///   - the count starts at 1, the owner's own reference; each lookup holds one more while it reads
///   - <see cref="TryAcquire"/> only succeeds while the count is above zero, so a lookup never starts on a reader that is being disposed
///   - the reader owns a native mapping of the whole database: disposing it under a lookup is a fatal access violation, and never disposing it leaks the mapping
///   - lock-free: acquire is a compare-and-swap and release is one decrement
/// </remarks>
internal sealed class ReaderHolder
{
    private int _references = 1;
    private int _disposals;

    /// <summary>Creates a holder that owns <paramref name="reader"/> with one reference, the owner's.</summary>
    /// <param name="reader">The reader to serve lookups from; the holder disposes it.</param>
    internal ReaderHolder(Reader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        Reader = reader;
    }

    /// <summary>Gets the reader. Read it only while holding a reference.</summary>
    internal Reader Reader { get; }

    /// <summary>Gets how many times the reader was disposed: 0 while referenced, 1 afterwards.</summary>
    internal int DisposeCount => Volatile.Read(ref _disposals);

    /// <summary>Takes a reference for one lookup.</summary>
    /// <returns><see langword="true"/> when the reader is still alive and the caller must <see cref="Release"/>; <see langword="false"/> when it was already released for good.</returns>
    internal bool TryAcquire()
    {
        int current = Volatile.Read(ref _references);
        while (current > 0)
        {
            int seen = Interlocked.CompareExchange(ref _references, current + 1, current);
            if (seen == current)
            {
                return true;
            }

            current = seen;
        }

        return false;
    }

    /// <summary>Drops one reference; the reader is disposed when it was the last.</summary>
    internal void Release()
    {
        if (Interlocked.Decrement(ref _references) == 0)
        {
            Reader.Dispose();
            Interlocked.Increment(ref _disposals);
        }
    }
}
