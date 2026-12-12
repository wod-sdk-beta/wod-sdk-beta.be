namespace WoD.Sdk.Beta.Be.Media.Images;

/// <summary>Checks overlay specs against the image limits before any pixel is read, so an untrusted spec cannot loop, stall or amplify work.</summary>
internal static class ImageOverlayGuard
{
    private const float MinRelativeWidth = 0.01f;
    private const float MinFontSize = 4f;
    private const float MaxFontSize = 1024f;
    private const float MinLineWidth = 0.1f;

    public static void Check(ImageOptions limits, ImageWatermarkSpec? watermark, IReadOnlyList<TextOverlaySpec> texts)
    {
        if (watermark is not null && !(float.IsFinite(watermark.RelativeWidth) && watermark.RelativeWidth is >= MinRelativeWidth and <= 1f))
            throw Invalid($"A watermark's relative width must lie between {MinRelativeWidth} and 1.");
        Check(limits, texts);
    }

    public static void Check(ImageOptions limits, IReadOnlyList<TextOverlaySpec> texts)
    {
        if (texts.Count > limits.MaxOverlayTexts)
            throw Invalid($"At most {limits.MaxOverlayTexts} texts may be drawn, not {texts.Count}.");
        foreach (var text in texts)
            Check(limits, text);
    }

    private static void Check(ImageOptions limits, TextOverlaySpec text)
    {
        if (text.Text?.Length > limits.MaxTextLength)
            throw Invalid($"A text may hold at most {limits.MaxTextLength} characters.");
        if (text.FontSize is { } size && !(float.IsFinite(size) && size is >= MinFontSize and <= MaxFontSize))
            throw Invalid($"A font size must lie between {MinFontSize} and {MaxFontSize} pixels.");
        if (text.FontSize is null && !(float.IsFinite(text.RelativeFontSize) && text.RelativeFontSize is > 0f and <= 1f))
            throw Invalid("A relative font size must be above 0 and at most 1.");
        if (!(float.IsFinite(text.MaxWidth) && text.MaxWidth is >= MinLineWidth and <= 1f))
            throw Invalid($"A text's maximum width must lie between {MinLineWidth} and 1.");
        if (!float.IsFinite(text.Rotation) || !float.IsFinite(text.Margin))
            throw Invalid("A text's rotation and margin must be finite numbers.");
    }

    private static ImageRejectedException Invalid(string message) => new("image_overlay_invalid", message);
}
