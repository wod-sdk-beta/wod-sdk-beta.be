using System.Globalization;

namespace WoD.Sdk.Beta.Be.Media.Captions;

/// <summary>
/// Shared timecode parsing across caption formats (VTT/SRT clock times, TTML clock, frame and offset times). No input
/// throws: unreadable text and NaN read as zero, negative values read as zero, values past the <see cref="TimeSpan"/> range
/// clamp to <see cref="TimeSpan.MaxValue"/>.
/// </summary>
internal static class CaptionTimecodeMapper
{
    private const double MaxTicks = long.MaxValue;

    /// <summary>
    /// Parses a clock timecode of the form <c>[hh:]mm:ss[.,]fff</c> (VTT/SRT). Accepts either a dot or a
    /// comma decimal separator and an optional hours field. Returns <see cref="TimeSpan.Zero"/> when unparseable.
    /// </summary>
    /// <param name="value">The timecode text.</param>
    /// <returns>The parsed offset, zero when the input cannot be parsed, the longest offset when it is past the range.</returns>
    public static TimeSpan ParseClock(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return TimeSpan.Zero;

        var parts = value.Trim().Replace(',', '.').Split(':');
        switch (parts.Length)
        {
            case 3 when TryWhole(parts[0], out var hours) && TryWhole(parts[1], out var minutes) && TryFractional(parts[2], out var seconds):
                return FromSeconds((hours * 3600) + (minutes * 60) + seconds);
            case 2 when TryWhole(parts[0], out var shortMinutes) && TryFractional(parts[1], out var shortSeconds):
                return FromSeconds((shortMinutes * 60) + shortSeconds);
            default:
                return TimeSpan.Zero;
        }
    }

    /// <summary>
    /// Parses a TTML time expression: a clock time (<c>hh:mm:ss.fff</c>), an SMPTE frame clock (<c>hh:mm:ss:ff</c>, optional
    /// <c>.sub</c> sub-frames) or an offset with a metric (<c>h</c>, <c>m</c>, <c>s</c>, <c>ms</c>, <c>f</c> frames, <c>t</c>
    /// ticks; a bare number is seconds). Frames and ticks follow <paramref name="timeBase"/>.
    /// </summary>
    /// <param name="value">The TTML time expression.</param>
    /// <param name="timeBase">The document's frame and tick rates; the TTML defaults when null.</param>
    /// <returns>The parsed offset, zero when the input cannot be parsed, the longest offset when it is past the range.</returns>
    public static TimeSpan ParseTtml(string value, TtmlTimeBase? timeBase = null)
    {
        if (string.IsNullOrWhiteSpace(value)) return TimeSpan.Zero;

        var basis = timeBase ?? TtmlTimeBase.Default;
        var text = value.Trim();
        return text.Contains(':', StringComparison.Ordinal) ? ParseClockTime(text, basis) : ParseOffset(text, basis);
    }

    /// <summary>Converts seconds to an offset: NaN and negative values read as zero, values past the range clamp to the longest offset.</summary>
    /// <param name="seconds">The seconds.</param>
    /// <returns>The offset, rounded to the nearest tick.</returns>
    public static TimeSpan FromSeconds(double seconds)
    {
        if (double.IsNaN(seconds) || seconds <= 0) return TimeSpan.Zero;

        var ticks = Math.Round(seconds * TimeSpan.TicksPerSecond);
        return ticks >= MaxTicks ? TimeSpan.MaxValue : TimeSpan.FromTicks((long)ticks);
    }

    /// <summary>Converts milliseconds to an offset: zero and below read as zero, values past the range clamp to the longest offset.</summary>
    /// <param name="milliseconds">The milliseconds.</param>
    /// <returns>The offset.</returns>
    public static TimeSpan FromMilliseconds(long milliseconds)
    {
        if (milliseconds <= 0) return TimeSpan.Zero;

        return milliseconds >= long.MaxValue / TimeSpan.TicksPerMillisecond ? TimeSpan.MaxValue : TimeSpan.FromTicks(milliseconds * TimeSpan.TicksPerMillisecond);
    }

    /// <summary>Adds two non-negative offsets, clamping at the longest offset instead of overflowing.</summary>
    /// <param name="left">The first offset.</param>
    /// <param name="right">The second offset.</param>
    /// <returns>The sum, or <see cref="TimeSpan.MaxValue"/> when it does not fit.</returns>
    public static TimeSpan Add(TimeSpan left, TimeSpan right)
        => right.Ticks > TimeSpan.MaxValue.Ticks - left.Ticks ? TimeSpan.MaxValue : TimeSpan.FromTicks(left.Ticks + right.Ticks);

    /// <summary>
    /// Formats an offset as an <c>hh:mm:ss</c> clock timecode with a 3-digit fractional part, using
    /// <paramref name="fractionSeparator"/> (<c>'.'</c> for WebVTT, <c>','</c> for SubRip). Hours are not
    /// capped at 24 so long-form media formats correctly.
    /// </summary>
    /// <param name="offset">The offset to format (negative values are clamped to zero).</param>
    /// <param name="fractionSeparator">The decimal separator between seconds and milliseconds.</param>
    /// <returns>The formatted timecode, e.g. <c>01:02:03.400</c>.</returns>
    public static string FormatClock(TimeSpan offset, char fractionSeparator)
    {
        if (offset < TimeSpan.Zero) offset = TimeSpan.Zero;
        var hours = (int)offset.TotalHours;
        return string.Create(CultureInfo.InvariantCulture, $"{hours:D2}:{offset.Minutes:D2}:{offset.Seconds:D2}{fractionSeparator}{offset.Milliseconds:D3}");
    }

    private static TimeSpan ParseClockTime(string text, TtmlTimeBase basis)
    {
        var parts = text.Split(':');
        if (parts.Length != 4) return ParseClock(text);

        var frameParts = parts[3].Split('.', 2);
        if (!TryWhole(parts[0], out var hours) || !TryWhole(parts[1], out var minutes) || !TryWhole(parts[2], out var seconds) || !TryWhole(frameParts[0], out var frames))
            return TimeSpan.Zero;

        var subFrames = 0.0;
        if (frameParts.Length == 2 && !TryWhole(frameParts[1], out subFrames))
            return TimeSpan.Zero;

        return FromSeconds((hours * 3600) + (minutes * 60) + seconds + ((frames + (subFrames / basis.SubFrameRate)) / basis.FrameRate));
    }

    private static TimeSpan ParseOffset(string text, TtmlTimeBase basis)
    {
        var metric = text.EndsWith("ms", StringComparison.OrdinalIgnoreCase) ? "ms" : char.ToLowerInvariant(text[^1]).ToString();
        var numberText = metric is "h" or "m" or "s" or "f" or "t" or "ms" ? text[..^metric.Length] : text;
        if (!double.TryParse(numberText, NumberStyles.Float, CultureInfo.InvariantCulture, out var count))
            return TimeSpan.Zero;

        return FromSeconds(metric switch
        {
            "h" => count * 3600,
            "m" => count * 60,
            "ms" => count / 1000,
            "f" => count / basis.FrameRate,
            "t" => count / basis.TickRate,
            _ => count,
        });
    }

    private static bool TryWhole(string text, out double value)
        => double.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static bool TryFractional(string text, out double value)
        => double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
}
