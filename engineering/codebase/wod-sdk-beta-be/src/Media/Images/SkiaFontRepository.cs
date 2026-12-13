using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Options;
using SkiaSharp;

namespace WoD.Sdk.Beta.Be.Media.Images;

/// <summary>
/// Reads typefaces: configured font files first, then the platform's families through Skia's font manager, then a
/// fallback family that has the glyphs the text needs (Cyrillic, Uzbek Latin, …). A configured file that is missing, or
/// cannot be opened, is never remembered, so a font mounted after the first lookup is found on the next one.
/// </summary>
internal sealed class SkiaFontRepository
{
    private readonly IOptionsMonitor<ImageOptions> _options;
    private readonly Func<string, SKTypeface?> _openFile;
    private readonly ConcurrentDictionary<string, SKTypeface> _files = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="options">The configured fonts and default family.</param>
    public SkiaFontRepository(IOptionsMonitor<ImageOptions> options)
        : this(options, static path => SKTypeface.FromFile(path))
    {
    }

    internal SkiaFontRepository(IOptionsMonitor<ImageOptions> options, Func<string, SKTypeface?> openFile)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(openFile);
        _options = options;
        _openFile = openFile;
    }

    public SKTypeface Find(string? family, bool bold, bool italic, string text)
    {
        var current = _options.CurrentValue;
        family ??= current.DefaultFontFamily;
        var style = new SKFontStyle(
            bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
            SKFontStyleWidth.Normal,
            italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);

        var typeface = (family is not null ? FromFile(family, current) : null)
            ?? (family is not null ? SKTypeface.FromFamilyName(family, style) : null)
            ?? SKTypeface.FromFamilyName(null, style)
            ?? SKTypeface.Default;
        return Covering(typeface, style, text);
    }

    private SKTypeface? FromFile(string family, ImageOptions current)
    {
        if (!current.Fonts.TryGetValue(family, out var path))
            return null;

        if (_files.TryGetValue(path, out var cached))
            return cached;

        if (!File.Exists(path) || _openFile(path) is not { } typeface)
            return null;

        return _files.GetOrAdd(path, typeface);
    }

    /// <summary>The typeface itself when it draws every character, else a platform family that draws the first missing one.</summary>
    private static SKTypeface Covering(SKTypeface typeface, SKFontStyle style, string text)
    {
        using var font = new SKFont(typeface);
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune) || font.ContainsGlyph(rune.Value))
                continue;

            return SKFontManager.Default.MatchCharacter(typeface.FamilyName, style, null, rune.Value) ?? typeface;
        }

        return typeface;
    }
}
