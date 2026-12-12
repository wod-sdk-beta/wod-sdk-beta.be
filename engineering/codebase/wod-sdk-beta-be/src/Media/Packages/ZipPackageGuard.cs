using System.IO.Compression;

namespace WoD.Sdk.Beta.Be.Media.Packages;

/// <summary>Checks a zip-based package (XLSX, DOCX) against an entry count and an expanded size before any document library opens it.</summary>
internal static class ZipPackageGuard
{
    /// <summary>
    /// Finds why <paramref name="package"/> is over a limit, counting the bytes as each entry is decompressed because the sizes a zip
    /// declares are the attacker's to state; leaves the stream at its start. A stream that is not a zip throws <see cref="InvalidDataException"/>.
    /// </summary>
    /// <param name="package">The seekable package stream.</param>
    /// <param name="maxEntries">The most entries (parts) the package may hold.</param>
    /// <param name="maxUncompressedBytes">The most bytes the package may expand to.</param>
    /// <param name="kind">What the package is called in the message, such as <c>workbook</c>.</param>
    /// <returns>The refusal message, or null when the package is within both limits.</returns>
    public static string? Refusal(Stream package, int maxEntries, long maxUncompressedBytes, string kind)
    {
        try
        {
            using var archive = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
            if (archive.Entries.Count > maxEntries)
                return $"The {kind} holds {archive.Entries.Count} entries, over the {maxEntries}-entry limit.";

            var total = 0L;
            var chunk = new byte[81920];
            foreach (var entry in archive.Entries)
            {
                using var stream = entry.Open();
                int read;
                while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
                {
                    total += read;
                    if (total > maxUncompressedBytes)
                        return $"The {kind} expands past the {maxUncompressedBytes}-byte limit.";
                }
            }

            return null;
        }
        finally
        {
            package.Position = 0;
        }
    }
}
