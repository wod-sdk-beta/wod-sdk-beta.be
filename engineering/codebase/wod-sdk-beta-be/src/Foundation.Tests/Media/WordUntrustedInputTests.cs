using System.IO.Compression;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Media.Word;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Media;

/// <summary>Untrusted DOCX packages: zip bombs and packages with too many parts are refused before the document is opened.</summary>
public sealed class WordUntrustedInputTests
{
    [Fact]
    public async Task ReadInfo_ShouldRefuseAPackageThatExpandsPastTheLimit()
    {
        var word = Build(options => options.MaxUncompressedBytes = 1024 * 1024);
        var docx = await Docx(bombBytes: 5 * 1024 * 1024);

        (await Reason(() => word.ReadInfoAsync(new MemoryStream(docx)))).Should().Be("word_too_large");
    }

    [Fact]
    public async Task ExtractText_ShouldRefuseAPackageWithTooManyParts()
    {
        var word = Build(options => options.MaxParts = 5);
        var docx = await Docx(extraParts: 10);

        (await Reason(() => word.ExtractTextAsync(new MemoryStream(docx)))).Should().Be("word_too_large");
    }

    [Fact]
    public async Task FillTemplate_ShouldRefuseAPackageThatExpandsPastTheLimit()
    {
        var word = Build(options => options.MaxUncompressedBytes = 1024 * 1024);
        var spec = new WordTemplateSpec { Data = System.Text.Json.JsonSerializer.SerializeToElement(new { name = "Ada" }) };
        var docx = await Docx(bombBytes: 5 * 1024 * 1024);

        (await Reason(() => word.FillTemplateAsync(new MemoryStream(docx), spec))).Should().Be("word_too_large");
    }

    [Fact]
    public async Task ReadInfo_ShouldStillReadADocumentWithinTheLimits()
    {
        var word = Build(options =>
        {
            options.MaxParts = 50;
            options.MaxUncompressedBytes = 10 * 1024 * 1024;
        });

        var info = await word.ReadInfoAsync(new MemoryStream(await Docx()));

        info.Words.Should().BeGreaterThan(0);
    }

    private static async Task<string> Reason(Func<Task> act)
        => (await act.Should().ThrowAsync<WordRejectedException>()).Which.Reason;

    private static IWordService Build(Action<WordOptions>? configure = null)
        => new ServiceCollection().AddWordProcessing(configure).BuildServiceProvider().GetRequiredService<IWordService>();

    /// <summary>A small document, optionally with a zip-bomb part or many extra parts added to its package.</summary>
    private static async Task<byte[]> Docx(int bombBytes = 0, int extraParts = 0)
    {
        var built = await Build().FromMarkdownAsync("# Title\n\nSome words in a paragraph.");
        if (bombBytes == 0 && extraParts == 0)
            return built.Content;

        using var buffer = new MemoryStream();
        buffer.Write(built.Content);
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Update, leaveOpen: true))
        {
            if (bombBytes > 0)
            {
                using var bomb = archive.CreateEntry("word/bomb.bin", CompressionLevel.SmallestSize).Open();
                bomb.Write(new byte[bombBytes]);
            }

            for (var part = 0; part < extraParts; part++)
                archive.CreateEntry($"word/extra{part}.bin").Open().Dispose();
        }

        return buffer.ToArray();
    }
}
