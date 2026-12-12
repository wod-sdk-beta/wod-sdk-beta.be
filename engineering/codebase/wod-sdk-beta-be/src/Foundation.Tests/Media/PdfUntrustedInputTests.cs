using System.Diagnostics;
using System.Globalization;
using System.Text;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using WoD.Sdk.Beta.Be.Media.Pdf;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Media;

/// <summary>Untrusted PDFs and specs: image bombs, repeated page lists, aggregate budgets, split output and faults that must be a refusal.</summary>
public sealed class PdfUntrustedInputTests
{
    [Fact]
    public async Task Compress_ShouldRefuseAJpegWhoseDeclaredSizeIsOverThePixelLimit()
    {
        var reason = await Reject(() => Build().CompressAsync(Stream(BombPdf(8_000, 8_000)), new PdfCompressSpec()));

        reason.Should().Be("pdf_image_too_large");
    }

    [Fact]
    public async Task Compress_ShouldReadTheDeclaredSizeFromTheLimitOption()
    {
        var pdf = Build(options => options.MaxImagePixels = 100_000_000);

        var result = await pdf.CompressAsync(Stream(BombPdf(8_000, 8_000)), new PdfCompressSpec());

        result.PageCount.Should().Be(1, "within the limit the image is only left alone: its stream is truncated and cannot be decoded");
    }

    [Fact]
    public async Task Compress_ShouldRefuseManyJpegsWhoseDeclaredSizesTogetherPassTheTotalPixelBudget()
    {
        var pdf = Build(options => options.MaxTotalImagePixels = 2_500_000);

        var reason = await Reject(() => pdf.CompressAsync(Stream(BombPdf(1_000, 1_000, images: 3)), new PdfCompressSpec()));

        reason.Should().Be("pdf_image_too_large");
    }

    [Fact]
    public async Task Compress_ShouldStillCompressManyJpegsWithinTheTotalPixelBudget()
    {
        var pdf = Build(options => options.MaxTotalImagePixels = 3_000_000);

        var result = await pdf.CompressAsync(Stream(BombPdf(1_000, 1_000, images: 3)), new PdfCompressSpec());

        result.PageCount.Should().Be(1);
    }

    [Fact]
    public async Task Compress_ShouldSpendTheTotalPixelBudgetOnceAcrossAllImagesOfTheOperation()
    {
        var pdf = Build(options => options.MaxTotalImagePixels = 1_500_000);

        (await Reject(() => pdf.CompressAsync(Stream(BombPdf(1_000, 1_000, images: 2)), new PdfCompressSpec()))).Should().Be("pdf_image_too_large");
        (await pdf.CompressAsync(Stream(BombPdf(1_000, 1_000, images: 1)), new PdfCompressSpec())).PageCount.Should().Be(1, "each operation starts with a full budget");
    }

    [Fact]
    public async Task Extract_ShouldRefuseMoreRangesThanThePageLimit()
    {
        var pdf = Build(options => options.MaxPages = 50);
        var ranges = Enumerable.Repeat(PdfPageRange.Single(1), 51).ToList();

        (await Reject(() => pdf.ExtractPagesAsync(Stream(PagesPdf(3)), ranges))).Should().Be("pdf_page_range_invalid");
    }

    [Fact]
    public async Task Extract_ShouldStopImportingAtThePageLimit_NotAfterTheWholeList()
    {
        var ranges = PdfPageRange.Parse(string.Join(',', Enumerable.Repeat("1-", 2000)));
        var clock = Stopwatch.StartNew();

        var reason = await Reject(() => Build().ExtractPagesAsync(Stream(PagesPdf(150)), ranges));

        reason.Should().Be("pdf_too_large");
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2), "the guard fires at page 2001, not after 300000 imports");
    }

    [Fact]
    public async Task Merge_ShouldRefuseInputsOverTheTotalByteBudget()
    {
        var one = PagesPdf(3);
        var pdf = Build(options => options.MaxTotalInputBytes = one.Length + (one.Length / 2));

        (await Reject(() => pdf.MergeAsync([Stream(one), Stream(one)]))).Should().Be("pdf_too_large");
    }

    [Fact]
    public async Task FromImages_ShouldRefuseImagesOverTheTotalByteBudget()
    {
        var picture = Png(300, 300);
        var pdf = Build(options => options.MaxTotalInputBytes = picture.Length + (picture.Length / 2));

        (await Reject(() => pdf.FromImagesAsync([Stream(picture), Stream(picture)], new PdfImagesSpec()))).Should().Be("pdf_too_large");
    }

    [Fact]
    public async Task Split_ShouldRefuseMorePartsThanTheCap()
    {
        var pdf = Build(options => options.MaxSplitParts = 3);

        (await Reject(() => pdf.SplitAsync(Stream(PagesPdf(10)), 1))).Should().Be("pdf_too_large");
    }

    [Fact]
    public async Task Split_ShouldRefuseOutputOverTheByteBudget()
    {
        var pdf = Build(options => options.MaxOutputBytes = 1);

        (await Reject(() => pdf.SplitAsync(Stream(PagesPdf(4)), 1))).Should().Be("pdf_too_large");
    }

    [Fact]
    public async Task Split_ShouldCheckCancellationBetweenParts()
    {
        using var canceled = new CancellationTokenSource();
        using var source = new CancelsAtEnd(PagesPdf(4), canceled);

        var act = () => Build().SplitAsync(source, 1, canceled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Split_ShouldStillSplitWithinTheLimits()
    {
        var parts = await Build().SplitAsync(Stream(PagesPdf(5)), 2);

        parts.Select(part => part.PageCount).Should().Equal(2, 2, 1);
    }

    [Fact]
    public async Task Split_ShouldRefuseAZeroPageCountAsAPdfRejection()
        => (await Reject(() => Build().SplitAsync(Stream(PagesPdf(2)), 0))).Should().Be("pdf_split_invalid");

    [Fact]
    public async Task Encrypt_ShouldRefuseAnEmptyOwnerPasswordAsAPdfRejection()
        => (await Reject(() => Build().EncryptAsync(Stream(PagesPdf(1)), new PdfEncryptSpec { OwnerPassword = string.Empty }))).Should().Be("pdf_password_required");

    [Fact]
    public async Task Decrypt_ShouldRefuseAnEmptyPasswordAsAPdfRejection()
        => (await Reject(() => Build().DecryptAsync(Stream(PagesPdf(1)), string.Empty))).Should().Be("pdf_password_required");

    [Fact]
    public async Task Watermark_ShouldRefuseEmptyTextAsAPdfRejection()
        => (await Reject(() => Build().AddWatermarkAsync(Stream(PagesPdf(1)), new PdfWatermarkSpec { Text = " " }))).Should().Be("pdf_watermark_invalid");

    private static async Task<string> Reject(Func<Task> act)
        => (await act.Should().ThrowAsync<PdfRejectedException>()).Which.Reason;

    private static IPdfService Build(Action<PdfOptions>? configure = null)
        => new ServiceCollection().AddPdfProcessing(configure).BuildServiceProvider().GetRequiredService<IPdfService>();

    private static MemoryStream Stream(byte[] bytes) => new(bytes);

    /// <summary>A source that cancels its token once it has been read to the end, so the cancellation lands between the service's later steps.</summary>
    private sealed class CancelsAtEnd(byte[] bytes, CancellationTokenSource canceled) : MemoryStream(bytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await base.ReadAsync(buffer, cancellationToken);
            if (read == 0)
                await canceled.CancelAsync();
            return read;
        }
    }

    private static byte[] Png(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
            canvas.Clear(SKColors.SteelBlue);
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    /// <summary>A PDF of <paramref name="pages"/> empty pages.</summary>
    private static byte[] PagesPdf(int pages)
    {
        var kids = string.Join(' ', Enumerable.Range(0, pages).Select(index => $"{3 + index} 0 R"));
        List<byte[]> objects =
        [
            Text("<< /Type /Catalog /Pages 2 0 R >>"),
            Text($"<< /Type /Pages /Kids [{kids}] /Count {pages} >>"),
        ];
        objects.AddRange(Enumerable.Range(0, pages).Select(_ => Text("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>")));
        return Assemble(objects);
    }

    /// <summary>A one-page PDF whose <paramref name="images"/> images are each a JPEG header that declares a size and has no pixel data behind it.</summary>
    private static byte[] BombPdf(int width, int height, int images = 1)
    {
        byte[] jpeg =
        [
            0xFF, 0xD8,
            0xFF, 0xDB, 0x00, 0x43, 0x00, .. Enumerable.Repeat((byte)1, 64),
            0xFF, 0xC0, 0x00, 0x0B, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x01, 0x01, 0x11, 0x00,
            0xFF, 0xC4, 0x00, 0x1F, 0x00, 0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11,
            0xFF, 0xDA, 0x00, 0x08, 0x01, 0x01, 0x00, 0x00, 0x3F, 0x00,
            0x00, 0x00, 0xFF, 0xD9,
        ];
        byte[] image =
        [
            .. Text(string.Create(CultureInfo.InvariantCulture, $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n")),
            .. jpeg,
            .. Text("\nendstream"),
        ];
        var names = string.Concat(Enumerable.Range(0, images).Select(index => string.Create(CultureInfo.InvariantCulture, $"/Im{index} {4 + index} 0 R ")));
        List<byte[]> objects =
        [
            Text("<< /Type /Catalog /Pages 2 0 R >>"),
            Text("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Text($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /XObject << {names}>> >> >>"),
        ];
        objects.AddRange(Enumerable.Repeat(image, images));
        return Assemble(objects);
    }

    private static byte[] Text(string text) => Encoding.Latin1.GetBytes(text);

    /// <summary>Writes the objects in order as <c>1 0 obj</c>, <c>2 0 obj</c>, … with a true cross-reference table; object 1 is the catalog.</summary>
    private static byte[] Assemble(List<byte[]> objects)
    {
        using var pdf = new MemoryStream();
        void Write(byte[] bytes) => pdf.Write(bytes);
        Write(Text("%PDF-1.7\n"));
        var offsets = new List<long>();
        for (var index = 0; index < objects.Count; index++)
        {
            offsets.Add(pdf.Position);
            Write(Text(string.Create(CultureInfo.InvariantCulture, $"{index + 1} 0 obj\n")));
            Write(objects[index]);
            Write(Text("\nendobj\n"));
        }

        var xref = pdf.Position;
        Write(Text(string.Create(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n")));
        foreach (var offset in offsets)
            Write(Text(string.Create(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n")));
        Write(Text(string.Create(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n")));
        return pdf.ToArray();
    }
}
