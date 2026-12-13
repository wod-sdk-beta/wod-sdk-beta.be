using System.Runtime.CompilerServices;
using WoD.Sdk.Beta.Be.Storage.Core;
using WoD.Sdk.Beta.Be.Storage.FileSystem.Extensions;

namespace WoD.Sdk.Beta.Be.Storage.FileSystem;

/// <summary>
/// Accesses blobs on the local filesystem under a configured root. Logical blob
/// paths map to files under the root; all access is traversal-guarded so a path can never escape the root.
/// Content types are not persisted (the local file store has nowhere to keep them). Thread-safe.
/// A save writes a temporary file and swaps it in with one rename, so a crash or a cancelled upload never leaves
/// a partial blob; listings skip the temporary files. A read opens the file directly, so a blob removed between a check and
/// the open reads as missing, not as an error; a listing starts at the prefix's directory and never walks its siblings.
/// </summary>
public sealed class LocalFileBlobRepository : IBlobRepository
{
    private readonly string _root;

    /// <summary>Creates the store rooted at <paramref name="rootPath"/>, creating the directory if needed.</summary>
    /// <param name="rootPath">The base directory under which blobs are stored.</param>
    public LocalFileBlobRepository(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        _root = Path.GetFullPath(rootPath);
        Directory.CreateDirectory(_root);
    }

    /// <inheritdoc />
    public async Task SaveAsync(string path, Stream content, string? contentType = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        var fullPath = BlobStoragePathMapper.ResolveUnderRoot(_root, path);
        await content.CopyToFileAsync(fullPath, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<Stream?> OpenReadAsync(string path, CancellationToken cancellationToken = default)
    {
        var fullPath = BlobStoragePathMapper.ResolveUnderRoot(_root, path);
        try
        {
            return Task.FromResult<Stream?>(new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read));
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException
            || (exception is UnauthorizedAccessException && Directory.Exists(fullPath)))
        {
            return Task.FromResult<Stream?>(null);   // a folder is no blob either
        }
    }

    /// <inheritdoc />
    public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default)
        => Task.FromResult(File.Exists(BlobStoragePathMapper.ResolveUnderRoot(_root, path)));

    /// <inheritdoc />
    public Task<bool> DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        var fullPath = BlobStoragePathMapper.ResolveUnderRoot(_root, path);
        if (!File.Exists(fullPath)) return Task.FromResult(false);

        File.Delete(fullPath);
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task<BlobInfo?> GetInfoAsync(string path, CancellationToken cancellationToken = default)
    {
        var fullPath = BlobStoragePathMapper.ResolveUnderRoot(_root, path);
        return Task.FromResult(File.Exists(fullPath) ? ToBlobInfo(new FileInfo(fullPath)) : null);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<BlobInfo> ListAsync(string? prefix = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var normalizedPrefix = BlobStoragePathMapper.NormalizePrefix(prefix);
        var start = PrefixDirectory(normalizedPrefix);
        if (Directory.Exists(start))
        {
            foreach (var file in Directory.EnumerateFiles(start, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (AtomicFileExtensions.IsTemporaryFile(file))
                    continue;

                var info = ToBlobInfo(new FileInfo(file));
                if (normalizedPrefix is null || info.Path.StartsWith(normalizedPrefix, StringComparison.Ordinal))
                    yield return info;
            }
        }

        await Task.CompletedTask;
    }

    /// <summary>The deepest directory every blob under <paramref name="normalizedPrefix"/> lives in; the root for no prefix or a bare name.</summary>
    private string PrefixDirectory(string? normalizedPrefix)
    {
        var slash = normalizedPrefix?.LastIndexOf('/') ?? -1;
        return slash < 0 ? _root : Path.Combine(_root, normalizedPrefix![..slash]);
    }

    private BlobInfo ToBlobInfo(FileInfo info)
        => new()
        {
            Path = Path.GetRelativePath(_root, info.FullName).Replace('\\', '/'),
            SizeBytes = info.Length,
            LastModified = info.LastWriteTimeUtc,
        };
}
