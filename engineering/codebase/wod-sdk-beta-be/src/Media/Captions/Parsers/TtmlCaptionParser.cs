using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace WoD.Sdk.Beta.Be.Media.Captions.Parsers;

/// <summary>
/// Parses TTML/DFXP XML into caption segments from paragraphs in any namespace.
/// Resolves begin/end or begin/duration (clock, SMPTE frame, and h/m/s/ms/f/t offset times, with the document's
/// <c>ttp:frameRate</c>, <c>ttp:frameRateMultiplier</c>, <c>ttp:subFrameRate</c> and <c>ttp:tickRate</c>), flattens inline spans, and
/// collapses whitespace. An end before the start reads as the start; times past the range clamp; frames count non-drop.
/// </summary>
public sealed partial class TtmlCaptionParser : ITtmlCaptionParser
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRuns();

    /// <inheritdoc />
    public IReadOnlyList<CaptionSegment> Parse(string ttmlContent)
    {
        if (string.IsNullOrWhiteSpace(ttmlContent)) return [];

        XDocument document;
        try
        {
            document = XDocument.Parse(ttmlContent);
        }
        catch (XmlException)
        {
            return [];
        }

        var timeBase = TtmlTimeBase.From(document.Root);
        var segments = new List<CaptionSegment>();

        foreach (var paragraph in document.Descendants().Where(static e => e.Name.LocalName == "p"))
        {
            var beginRaw = AttributeByLocalName(paragraph, "begin");
            if (beginRaw is null) continue;

            var start = CaptionTimecodeMapper.ParseTtml(beginRaw, timeBase);

            var endRaw = AttributeByLocalName(paragraph, "end");
            var end = endRaw is not null
                ? CaptionTimecodeMapper.ParseTtml(endRaw, timeBase)
                : AttributeByLocalName(paragraph, "dur") is { } durRaw
                    ? CaptionTimecodeMapper.Add(start, CaptionTimecodeMapper.ParseTtml(durRaw, timeBase))
                    : start;

            var text = WhitespaceRuns().Replace(TextOf(paragraph), " ").Trim();

            if (text.Length > 0)
                segments.Add(new CaptionSegment { Start = start, End = end < start ? start : end, Text = text });
        }

        return segments;
    }

    private static string? AttributeByLocalName(XElement element, string localName)
        => element.Attributes().FirstOrDefault(a => a.Name.LocalName == localName)?.Value;

    /// <summary>The paragraph's text in document order, a <c>br</c> as a space; walks the nodes iteratively so nesting depth cannot exhaust the stack.</summary>
    private static string TextOf(XElement paragraph)
    {
        var builder = new StringBuilder();
        foreach (var node in paragraph.DescendantNodes())
        {
            switch (node)
            {
                case XText text:
                    builder.Append(text.Value);
                    break;
                case XElement { Name.LocalName: "br" }:
                    builder.Append(' ');
                    break;
                default:
                    break;
            }
        }

        return builder.ToString();
    }
}
