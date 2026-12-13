using System.Globalization;
using System.Xml.Linq;

namespace WoD.Sdk.Beta.Be.Media.Captions;

/// <summary>
/// The TTML parameters that turn frame and tick counts into time, read from the root element:
/// <c>ttp:frameRate</c> (default 30), <c>ttp:frameRateMultiplier</c> (<c>num den</c>, default 1), <c>ttp:subFrameRate</c>
/// (default 1) and <c>ttp:tickRate</c> (default <c>frameRate x subFrameRate</c> when a frame rate is declared, else 1).
/// A value that is missing, not a number or not above zero reads as its default.
/// </summary>
/// <param name="FrameRate">Effective frames per second: the frame rate times the multiplier.</param>
/// <param name="SubFrameRate">Sub-frames per frame.</param>
/// <param name="TickRate">Ticks per second.</param>
internal readonly record struct TtmlTimeBase(double FrameRate, double SubFrameRate, double TickRate)
{
    private const double DefaultFrameRate = 30;

    /// <summary>Gets the time base of a document that declares none.</summary>
    public static TtmlTimeBase Default { get; } = new(DefaultFrameRate, 1, 1);

    /// <summary>Reads the time base from a TTML root element (attributes are matched by local name).</summary>
    /// <param name="root">The <c>tt</c> element, or null.</param>
    /// <returns>The time base the document declares, with defaults for what it leaves out.</returns>
    public static TtmlTimeBase From(XElement? root)
    {
        var declaredFrameRate = Positive(Parameter(root, "frameRate"));
        var subFrameRate = Positive(Parameter(root, "subFrameRate")) ?? 1;
        var tickRate = Positive(Parameter(root, "tickRate")) ?? (declaredFrameRate is { } declared ? declared * subFrameRate : 1);
        return new((declaredFrameRate ?? DefaultFrameRate) * Multiplier(Parameter(root, "frameRateMultiplier")), subFrameRate, tickRate);
    }

    private static string? Parameter(XElement? root, string localName)
        => root?.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == localName)?.Value;

    private static double? Positive(string? text)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value > 0 ? value : null;

    private static double Multiplier(string? text)
    {
        var parts = text?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts is { Length: 2 } && Positive(parts[0]) is { } numerator && Positive(parts[1]) is { } denominator ? numerator / denominator : 1;
    }
}
