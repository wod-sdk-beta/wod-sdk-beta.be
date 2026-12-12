namespace WoD.Sdk.Beta.Be.Media.Pdf;

/// <summary>Holds the limits and fonts that steer PDF processing.</summary>
/// <remarks>Set in code with <c>AddPdfProcessing(o => …)</c> or in the host section <c>Media:Pdf</c>, which is applied last.</remarks>
public sealed record PdfOptions
{
    /// <summary>The host configuration section.</summary>
    public const string SectionName = "Media:Pdf";

    /// <summary>Gets or sets the largest input accepted, in bytes. Default 100 MB.</summary>
    public long MaxInputBytes { get; set; } = 100L * 1024 * 1024;

    /// <summary>Gets or sets the most pages an input or result may have. Default 2000.</summary>
    public int MaxPages { get; set; } = 2000;

    /// <summary>Gets or sets the most pixels one embedded JPEG may decode to when compressing, guarding against decompression bombs. Default 50 megapixels.</summary>
    public long MaxImagePixels { get; set; } = 50_000_000;

    /// <summary>Gets or sets the most pixels all the embedded JPEGs of one compress operation may decode to together. Default 400 megapixels.</summary>
    public long MaxTotalImagePixels { get; set; } = 400_000_000;

    /// <summary>Gets or sets the most bytes all the inputs of one merge or images-to-PDF operation may total. Default 250 MB.</summary>
    public long MaxTotalInputBytes { get; set; } = 250L * 1024 * 1024;

    /// <summary>Gets or sets the most parts one split may produce. Default 500.</summary>
    public int MaxSplitParts { get; set; } = 500;

    /// <summary>Gets or sets the most bytes all the parts of one split may total. Default 500 MB.</summary>
    public long MaxOutputBytes { get; set; } = 500L * 1024 * 1024;

    /// <summary>Gets or sets the font family stamps use when they name none; null takes a sans-serif the platform has.</summary>
    public string? DefaultFontFamily { get; set; }

    /// <summary>Gets font files by family name; they win over system fonts.</summary>
    public Dictionary<string, string> Fonts { get; } = new(StringComparer.OrdinalIgnoreCase);
}
