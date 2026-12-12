namespace WoD.Sdk.Beta.Be.Media.Pdf;

/// <summary>Spends one pixel allowance across every JPEG a single compress operation decodes, so many small images cannot add up to a bomb.</summary>
/// <param name="perImage">The most pixels one image may declare.</param>
/// <param name="total">The most pixels all the images of the operation may declare together.</param>
internal sealed class PdfPixelBudget(long perImage, long total)
{
    private long _remaining = total;
    private readonly long _total = total;

    /// <summary>Charges the size an image declares in its header, before any pixel memory is allocated for it.</summary>
    public void Spend(int width, int height)
    {
        var pixels = (long)width * height;
        if (pixels > perImage)
            throw new PdfRejectedException("pdf_image_too_large", $"An embedded image is {width}×{height}, over the {perImage}-pixel limit.");

        if (pixels > _remaining)
            throw new PdfRejectedException("pdf_image_too_large", $"The embedded images together pass the {_total}-pixel limit.");

        _remaining -= pixels;
    }
}
