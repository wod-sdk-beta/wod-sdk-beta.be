using System.Text;
using AwesomeAssertions;
using WoD.Sdk.Beta.Be.Storage.Core;
using WoD.Sdk.Beta.Be.Storage.FileSystem;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Storage;

/// <summary>Local blob storage and path rules: folder-style prefixes list, unsafe paths and prefixes are refused.</summary>
public sealed class LocalBlobStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"blobs-{Guid.NewGuid():N}");

    [Fact]
    public async Task ListAsync_ShouldAcceptAFolderStylePrefix()
    {
        var blobs = new LocalFileBlobRepository(_root);
        await blobs.SaveAsync("avatars/u1.png", new MemoryStream(Encoding.UTF8.GetBytes("a")));
        await blobs.SaveAsync("avatarsets/x.png", new MemoryStream(Encoding.UTF8.GetBytes("b")));

        var listed = new List<string>();
        await foreach (var blob in blobs.ListAsync("avatars/"))
            listed.Add(blob.Path);

        listed.Should().Equal("avatars/u1.png");
    }

    [Fact]
    public async Task ListAsync_ShouldNotEnumerateOutsideThePrefixDirectory()
    {
        if (OperatingSystem.IsWindows())
            return;   // the sealed sibling needs a Unix permission mode

        var blobs = new LocalFileBlobRepository(_root);
        await blobs.SaveAsync("avatars/u1.png", new MemoryStream(Encoding.UTF8.GetBytes("a")));
        var sibling = Path.Combine(_root, "sealed");
        Directory.CreateDirectory(sibling);
        await File.WriteAllTextAsync(Path.Combine(sibling, "secret.txt"), "s");
        File.SetUnixFileMode(sibling, UnixFileMode.None);
        try
        {
            var listed = new List<string>();
            await foreach (var blob in blobs.ListAsync("avatars/"))
                listed.Add(blob.Path);

            var absent = new List<string>();
            await foreach (var blob in blobs.ListAsync("nothing/here/"))
                absent.Add(blob.Path);

            listed.Should().Equal("avatars/u1.png");
            absent.Should().BeEmpty();
        }
        finally
        {
            File.SetUnixFileMode(sibling, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task OpenReadAsync_ShouldReturnNull_ForAMissingFile()
    {
        var blobs = new LocalFileBlobRepository(_root);
        await blobs.SaveAsync("avatars/u1.png", new MemoryStream(Encoding.UTF8.GetBytes("a")));

        (await blobs.OpenReadAsync("avatars/missing.png")).Should().BeNull();
        (await blobs.OpenReadAsync("no-such-folder/missing.png")).Should().BeNull();
        (await blobs.OpenReadAsync("avatars")).Should().BeNull("a folder is no blob");
        await using var present = await blobs.OpenReadAsync("avatars/u1.png");
        present.Should().NotBeNull();
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("avatars/", "avatars/")]
    [InlineData("/avatars/u1", "avatars/u1")]
    [InlineData("a\\b/", "a/b/")]
    public void NormalizePrefix_ShouldKeepOneTrailingSlash(string? prefix, string? expected)
        => BlobStoragePathMapper.NormalizePrefix(prefix).Should().Be(expected);

    [Theory]
    [InlineData("../etc/")]
    [InlineData("a//b")]
    [InlineData("avatars//")]
    public void NormalizePrefix_ShouldRefuseUnsafeSegments(string prefix)
    {
        var act = () => BlobStoragePathMapper.NormalizePrefix(prefix);

        act.Should().Throw<ArgumentException>();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
