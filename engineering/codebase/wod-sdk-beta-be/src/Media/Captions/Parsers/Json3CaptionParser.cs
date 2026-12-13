using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WoD.Sdk.Beta.Be.Media.Captions.Parsers;

/// <summary>
/// Parses YouTube <c>json3</c> text into one caption segment per accepted text-bearing event.
/// Concatenates text runs and collapses whitespace; invalid JSON, a root or event of another shape, and nesting past the
/// reader's depth yield no segments (or skip the event); a negative time reads as zero and one past the range clamps.
/// </summary>
public sealed partial class Json3CaptionParser : IJson3CaptionParser
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRuns();

    /// <inheritdoc />
    public IReadOnlyList<CaptionSegment> Parse(string json3Content)
    {
        if (string.IsNullOrWhiteSpace(json3Content)) return [];

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json3Content);
        }
        catch (JsonException)
        {
            return [];
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array)
                return [];

            var segments = new List<CaptionSegment>();

            foreach (var evt in events.EnumerateArray())
            {
                if (evt.ValueKind != JsonValueKind.Object || !TryMilliseconds(evt, "tStartMs", out var startMs))
                    continue;
                if (!evt.TryGetProperty("segs", out var segs) || segs.ValueKind != JsonValueKind.Array)
                    continue;

                var durationMs = TryMilliseconds(evt, "dDurationMs", out var dur) ? dur : 0;

                var builder = new StringBuilder();
                foreach (var seg in segs.EnumerateArray())
                    if (seg.ValueKind == JsonValueKind.Object && seg.TryGetProperty("utf8", out var utf8) && utf8.ValueKind == JsonValueKind.String)
                        builder.Append(utf8.GetString());

                var text = WhitespaceRuns().Replace(builder.ToString(), " ").Trim();
                if (text.Length == 0)
                    continue;

                var start = CaptionTimecodeMapper.FromMilliseconds(startMs);
                segments.Add(new CaptionSegment
                {
                    Start = start,
                    End = CaptionTimecodeMapper.Add(start, CaptionTimecodeMapper.FromMilliseconds(durationMs)),
                    Text = text,
                });
            }

            return segments;
        }
    }

    private static bool TryMilliseconds(JsonElement evt, string name, out long milliseconds)
    {
        milliseconds = 0;
        return evt.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out milliseconds);
    }
}
