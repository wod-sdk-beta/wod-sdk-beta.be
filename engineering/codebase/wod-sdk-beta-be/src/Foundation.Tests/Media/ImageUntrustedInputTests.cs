using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using WoD.Sdk.Beta.Be.Media.Images;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Media;

/// <summary>Untrusted image specs: overlays that would loop for ever, collages that decode too much, and faults that must be a refusal.</summary>
public sealed class ImageUntrustedInputTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Edit_ShouldRefuseATiledWatermarkWhoseTilesWouldNotEnd()
    {
        var spec = new ImageEditSpec { Watermark = new ImageWatermarkSpec { Content = Png(4000, 1), RelativeWidth = 0.01f, Tile = true } };

        (await Reason(() => Build().EditAsync(Stream(Png(200, 200)), spec))).Should().Be("image_overlay_too_dense");
    }

    [Fact]
    public async Task Edit_ShouldRefuseATiledWatermarkWithAZeroWidth()
    {
        var spec = new ImageEditSpec { Watermark = new ImageWatermarkSpec { Content = Png(4000, 1), RelativeWidth = 0f, Tile = true } };

        (await Reason(() => Build().EditAsync(Stream(Png(200, 200)), spec))).Should().Be("image_overlay_invalid");
    }

    [Fact]
    public async Task Edit_ShouldRefuseTiledTextWithAZeroFontSize()
    {
        var spec = new ImageEditSpec { Texts = [new TextOverlaySpec { Text = "DRAFT", FontSize = 0, Tile = true }] };

        (await Reason(() => Build().EditAsync(Stream(Png(200, 200)), spec))).Should().Be("image_overlay_invalid");
    }

    [Fact]
    public async Task Edit_ShouldRefuseTiledTextWhoseTilesAreTooMany()
    {
        var spec = new ImageEditSpec { Texts = [new TextOverlaySpec { Text = "a", FontSize = 4, Tile = true }] };

        (await Reason(() => Build().EditAsync(Stream(Png(2000, 2000)), spec))).Should().Be("image_overlay_too_dense");
    }

    [Theory]
    [InlineData(17, 5, 0.9f)]
    [InlineData(1, 2001, 0.9f)]
    [InlineData(1, 5, 0f)]
    public async Task Edit_ShouldRefuseTextsOutsideTheOverlayLimits(int count, int length, float maxWidth)
    {
        var text = new TextOverlaySpec { Text = new string('x', length), MaxWidth = maxWidth };
        var spec = new ImageEditSpec { Texts = [.. Enumerable.Repeat(text, count)] };

        (await Reason(() => Build().EditAsync(Stream(Png(200, 200)), spec))).Should().Be("image_overlay_invalid");
    }

    [Fact]
    public async Task Collage_ShouldRefuseTiledTextWithAZeroFontSize()
    {
        var spec = new CollageSpec { Width = 400, Texts = [new TextOverlaySpec { Text = "DRAFT", FontSize = 0, Tile = true }] };

        (await Reason(() => Build().CollageAsync([Stream(Png(100, 100))], spec))).Should().Be("image_overlay_invalid");
    }

    [Fact]
    public async Task Edit_ShouldStillTileAWatermarkAndTextWithinTheLimits()
    {
        var spec = new ImageEditSpec
        {
            Watermark = new ImageWatermarkSpec { Content = Png(40, 20, SKColors.Red), RelativeWidth = 0.1f, Tile = true },
            Texts = [new TextOverlaySpec { Text = "DRAFT", Tile = true }],
            Output = new ImageOutputSpec { Format = ImageFormat.Png },
        };

        var result = await Build().EditAsync(Stream(Png(400, 400, SKColors.White)), spec);

        (result.Width, result.Height).Should().Be((400, 400));
    }

    [Fact]
    public async Task Collage_ShouldRefuseInputsWhoseTotalPixelsPassTheBudget()
    {
        var images = Build(options => options.MaxCollagePixels = 100_000);

        (await Reason(() => images.CollageAsync([Stream(Png(200, 200)), Stream(Png(200, 200)), Stream(Png(200, 200))], new CollageSpec { Width = 400 })))
            .Should().Be("image_too_large");
    }

    [Fact]
    public async Task Collage_ShouldPlaceEachImageInItsCell_WhateverTheirSize()
    {
        SKColor[] colors = [SKColors.Red, SKColors.Lime, SKColors.Blue, SKColors.Yellow];
        var sources = colors.Select(color => (Stream)Stream(Png(1200, 900, color))).ToList();
        var spec = new CollageSpec { Width = 800, Columns = 2, Gap = 0, Padding = 0, Output = new ImageOutputSpec { Format = ImageFormat.Png } };

        var result = await Build().CollageAsync(sources, spec);

        (result.Width, result.Height).Should().Be((800, 600));
        using var bitmap = SKBitmap.Decode(result.Content);
        IsNear(bitmap.GetPixel(200, 150), SKColors.Red).Should().BeTrue();
        IsNear(bitmap.GetPixel(600, 150), SKColors.Lime).Should().BeTrue();
        IsNear(bitmap.GetPixel(200, 450), SKColors.Blue).Should().BeTrue();
        IsNear(bitmap.GetPixel(600, 450), SKColors.Yellow).Should().BeTrue();
    }

    [Fact]
    public async Task Edit_ShouldRefuseAnEmptyBackgroundColorAsAnImageRejection()
    {
        var spec = new ImageEditSpec { Output = new ImageOutputSpec { Background = string.Empty } };

        (await Reason(() => Build().EditAsync(Stream(Png(50, 50)), spec))).Should().Be("image_color_invalid");
    }

    /// <summary>Runs the call off the test thread with a deadline, so an endless loop fails the test instead of hanging it.</summary>
    private static async Task<string> Reason(Func<Task> act)
    {
        Func<Task> bounded = () => Task.Run(act).WaitAsync(Patience);
        return (await bounded.Should().ThrowAsync<ImageRejectedException>()).Which.Reason;
    }

    private static IImageService Build(Action<ImageOptions>? configure = null)
        => new ServiceCollection().AddImageProcessing(configure).BuildServiceProvider().GetRequiredService<IImageService>();

    private static MemoryStream Stream(byte[] bytes) => new(bytes);

    private static bool IsNear(SKColor actual, SKColor expected)
        => Math.Abs(actual.Red - expected.Red) <= 40 && Math.Abs(actual.Green - expected.Green) <= 40 && Math.Abs(actual.Blue - expected.Blue) <= 40;

    private static byte[] Png(int width, int height, SKColor? color = null)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
            canvas.Clear(color ?? SKColors.SteelBlue);
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }
}
