using WoD.Sdk.Beta.Be.Media.Packages;

namespace WoD.Sdk.Beta.Be.Media.Tabular;

/// <summary>Bounds untrusted tabular input: a capped read and, for XLSX, a check of the package before any workbook is built.</summary>
internal static class TabularInput
{
    public static TabularRowException TooLarge(string message) => new("tabular_too_large", message);

    /// <summary>Copies <paramref name="source"/> into memory, refusing it once it passes <paramref name="limit"/> bytes.</summary>
    public static async Task<MemoryStream> BufferAsync(Stream source, long limit, CancellationToken cancellationToken)
    {
        var buffer = new MemoryStream();
        try
        {
            var chunk = new byte[81920];
            int read;
            while ((read = await source.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + read > limit)
                    throw TooLarge($"The file is over the {limit}-byte input limit.");
                buffer.Write(chunk, 0, read);
            }

            buffer.Position = 0;
            return buffer;
        }
        catch
        {
            await buffer.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Refuses a package with too many entries or that expands past the limit, counting the bytes as each entry is decompressed
    /// because the sizes a zip declares are the attacker's to state; leaves the stream at its start.
    /// </summary>
    public static void CheckPackage(Stream package, TabularOptions limits)
    {
        try
        {
            if (ZipPackageGuard.Refusal(package, limits.MaxZipEntries, limits.MaxUncompressedBytes, "workbook") is { } refusal)
                throw TooLarge(refusal);
        }
        catch (InvalidDataException exception)
        {
            throw new TabularRowException("tabular_unreadable", "The file is not a workbook this library can read.", exception);
        }
    }
}
