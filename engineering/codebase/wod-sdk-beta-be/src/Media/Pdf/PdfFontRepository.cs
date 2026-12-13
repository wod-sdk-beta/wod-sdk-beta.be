using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using PdfSharp.Fonts;
using SkiaSharp;

namespace WoD.Sdk.Beta.Be.Media.Pdf;

/// <summary>
/// Reads font files for PDFsharp: configured files by family first, then the platform's families through Skia's font
/// manager, so stamps render on Linux and macOS without hard-coded font paths. Collection faces (<c>.ttc</c>) are
/// extracted, since PDFsharp embeds single fonts; bold is never simulated, so a family without a bold face renders
/// regular. A DI singleton installs it once per process as PDFsharp's fallback resolver (PDFsharp holds one resolver per
/// process, so the first repository wins and an application's own resolver still wins over it). The face cache is cleared
/// when <c>Media:Pdf</c> changes, and a lookup that finds nothing, or only a stand-in for a configured file that is not
/// there yet, is never remembered.
/// </summary>
internal sealed class PdfFontRepository : IFontResolver, IDisposable
{
    private static readonly Lock Gate = new();
    private static PdfFontRepository? s_installed;
    private readonly ConcurrentDictionary<string, Face> _faces = new(StringComparer.OrdinalIgnoreCase);
    private readonly IOptionsMonitor<PdfOptions> _options;
    private readonly Func<string, bool, bool, Face?> _platform;
    private readonly IDisposable? _subscription;

    public PdfFontRepository(IOptionsMonitor<PdfOptions> options)
        : this(options, PlatformFace)
    {
    }

    internal PdfFontRepository(IOptionsMonitor<PdfOptions> options, Func<string, bool, bool, Face?> platform)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(platform);
        _options = options;
        _platform = platform;
        _subscription = options.OnChange(_ => _faces.Clear());
    }

    /// <summary>Creates a repository and installs it when none is installed yet; the DI singleton factory.</summary>
    public static PdfFontRepository CreateInstalled(IOptionsMonitor<PdfOptions> options)
    {
        var repository = new PdfFontRepository(options);
        repository.Install();
        return repository;
    }

    /// <summary>Installs a repository for <paramref name="options"/> when none is installed (a service built without DI).</summary>
    public static void EnsureInstalled(IOptionsMonitor<PdfOptions> options)
    {
        lock (Gate)
        {
            if (s_installed is not null)
                return;
        }

        CreateInstalled(options);
    }

    /// <summary>Installs this repository as PDFsharp's fallback resolver unless one is installed already.</summary>
    /// <returns><see langword="true"/> when this repository is now the process's resolver.</returns>
    public bool Install()
    {
        lock (Gate)
        {
            if (s_installed is not null)
                return false;

            try
            {
                GlobalFontSettings.FallbackFontResolver = this;
            }
            catch (InvalidOperationException)
            {
                return false;
            }

            s_installed = this;
            return true;
        }
    }

    /// <inheritdoc />
    public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
    {
        var name = $"{familyName}|{(bold ? "b" : string.Empty)}{(italic ? "i" : string.Empty)}";
        if (_faces.TryGetValue(name, out var cached) && !cached.Provisional)
            return new FontResolverInfo(name, false, cached.SimulateItalic);

        if (Load(familyName, bold, italic) is not { } face)
            return null;

        _faces[name] = face;
        return new FontResolverInfo(name, false, face.SimulateItalic);
    }

    /// <inheritdoc />
    public byte[]? GetFont(string faceName)
    {
        if (_faces.TryGetValue(faceName, out var face))
            return face.Bytes;

        // The cache was cleared between the lookup and this read: resolve the same face again.
        var bar = faceName.LastIndexOf('|');
        if (bar <= 0)
            return null;

        var flags = faceName[(bar + 1)..];
        if (Load(faceName[..bar], flags.Contains('b', StringComparison.Ordinal), flags.Contains('i', StringComparison.Ordinal)) is not { } reloaded)
            return null;

        _faces[faceName] = reloaded;
        return reloaded.Bytes;
    }

    /// <summary>Stops listening for option changes; the face cache stays, so an installed resolver keeps answering.</summary>
    public void Dispose() => _subscription?.Dispose();

    private static Face? PlatformFace(string family, bool bold, bool italic)
    {
        var style = new SKFontStyle(
            bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
            SKFontStyleWidth.Normal,
            italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
        using var typeface = SKTypeface.FromFamilyName(family, style) ?? SKTypeface.FromFamilyName(null, style);
        if (typeface is null)
            return null;

        using var stream = typeface.OpenStream(out var collection);
        if (stream is null || stream.Length <= 0)
            return null;

        var bytes = new byte[stream.Length];
        stream.Read(bytes, bytes.Length);
        return new Face { Bytes = Standalone(bytes, collection), SimulateItalic = italic && !typeface.IsItalic };
    }

    private Face? Load(string family, bool bold, bool italic)
    {
        var configured = _options.CurrentValue.Fonts.TryGetValue(family, out var path) ? path : null;
        if (configured is not null && File.Exists(configured))
        {
            try
            {
                return new Face { Bytes = Standalone(File.ReadAllBytes(configured), 0), SimulateItalic = italic };
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Unreadable for now (being copied, or locked): treated like a file that is not there.
            }
        }

        var face = _platform(family, bold, italic);
        return face is not null && configured is not null ? face with { Provisional = true } : face;
    }

    /// <summary>A collection's face as a standalone font, since PDFsharp embeds single fonts only.</summary>
    private static byte[] Standalone(byte[] font, int collection)
        => TrueTypeCollectionMapper.IsCollection(font) ? TrueTypeCollectionMapper.Extract(font, collection) : font;

    internal sealed record Face
    {
        public required byte[] Bytes { get; init; }

        public required bool SimulateItalic { get; init; }

        /// <summary>Gets a value indicating whether the face stands in for a configured font file that could not be read.</summary>
        public bool Provisional { get; init; }
    }
}
