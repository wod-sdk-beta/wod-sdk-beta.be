using System.Text;
using AwesomeAssertions;
using WoD.Sdk.Beta.Be.Media.Captions;
using WoD.Sdk.Beta.Be.Media.Captions.Parsers;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Media.Captions;

/// <summary>TTML offsets, frames and ticks, SMPTE frame clocks, and the extreme values no caption parser may throw on.</summary>
public sealed class CaptionTimecodeTests
{
    private const string Namespaces = "xmlns=\"http://www.w3.org/ns/ttml\" xmlns:ttp=\"http://www.w3.org/ns/ttml#parameter\"";

    private readonly TtmlCaptionParser ttml = new();
    private readonly Json3CaptionParser json3 = new();

    [Theory]
    [InlineData("1.5s", 1500)]
    [InlineData("90s", 90_000)]
    [InlineData("1500ms", 1500)]
    [InlineData("0.5m", 30_000)]
    [InlineData("2m", 120_000)]
    [InlineData("1.5h", 5_400_000)]
    [InlineData("2h", 7_200_000)]
    [InlineData("12.25", 12_250)]
    [InlineData("00:00:05.250", 5_250)]
    [InlineData("01:02:03.5", 3_723_500)]
    public void OffsetTimesFollowTheirMetric(string begin, double milliseconds)
        => Begin(begin).Should().Be(TimeSpan.FromMilliseconds(milliseconds));

    [Theory]
    [InlineData("ttp:frameRate=\"25\"", "50f", 2_000)]
    [InlineData("ttp:frameRate=\"25\"", "13f", 520)]
    [InlineData("", "15f", 500)]
    [InlineData("ttp:frameRate=\"30\" ttp:frameRateMultiplier=\"1000 1001\"", "30f", 1_001)]
    [InlineData("ttp:frameRate=\"0\"", "15f", 500)]
    [InlineData("ttp:frameRate=\"abc\"", "15f", 500)]
    public void FrameOffsetsDivideByTheEffectiveFrameRate(string attributes, string begin, double milliseconds)
        => Begin(begin, attributes).Should().Be(TimeSpan.FromMilliseconds(milliseconds));

    [Theory]
    [InlineData("ttp:tickRate=\"10000000\"", "15000000t", 1_500)]
    [InlineData("ttp:tickRate=\"1000\"", "2500t", 2_500)]
    [InlineData("", "3t", 3_000)]
    [InlineData("ttp:frameRate=\"25\"", "50t", 2_000)]
    [InlineData("ttp:frameRate=\"25\" ttp:subFrameRate=\"4\"", "250t", 2_500)]
    [InlineData("ttp:tickRate=\"25\" ttp:frameRate=\"30\"", "50t", 2_000)]
    public void TickOffsetsDivideByTheTickRate(string attributes, string begin, double milliseconds)
        => Begin(begin, attributes).Should().Be(TimeSpan.FromMilliseconds(milliseconds));

    [Theory]
    [InlineData("ttp:frameRate=\"24\"", "00:00:01:12", 1_500)]
    [InlineData("", "00:01:02:15", 62_500)]
    [InlineData("ttp:frameRate=\"25\"", "01:00:00:00", 3_600_000)]
    [InlineData("ttp:frameRate=\"25\"", "00:00:00:24", 960)]
    public void SmpteClockTimesCountFrames(string attributes, string begin, double milliseconds)
        => Begin(begin, attributes).Should().Be(TimeSpan.FromMilliseconds(milliseconds));

    [Fact]
    public void SmpteSubFramesAreFractionsOfAFrame()
    {
        // 12 frames and 2 of 4 sub-frames at 24 fps after one second.
        var start = Begin("00:00:01:12.2", "ttp:frameRate=\"24\" ttp:subFrameRate=\"4\"");

        Math.Abs((start - TimeSpan.FromSeconds(1 + (12.5 / 24))).Ticks).Should().BeLessThanOrEqualTo(1);
    }

    [Fact]
    public void DurationsUseTheSameTimeBaseAsOffsets()
    {
        var segments = ttml.Parse(Document("ttp:frameRate=\"25\"", "<p begin=\"50f\" dur=\"25f\">one</p><p begin=\"10000000t\" dur=\"5t\">two</p>"));

        segments[0].Start.Should().Be(TimeSpan.FromSeconds(2));
        segments[0].End.Should().Be(TimeSpan.FromSeconds(3));
        segments[1].Start.Should().Be(TimeSpan.FromSeconds(400_000));
        segments[1].End.Should().Be(TimeSpan.FromSeconds(400_000) + TimeSpan.FromMilliseconds(200));
    }

    [Theory]
    [InlineData("1e300s")]
    [InlineData("1e300")]
    [InlineData("99999999999999h")]
    [InlineData("999999999999:00:00")]
    [InlineData("00:00:99999999999999999999")]
    [InlineData("1e300ms")]
    public void ValuesBeyondTheTimeSpanRangeClampToTheLongestOffset(string begin)
        => Begin(begin).Should().Be(TimeSpan.MaxValue);

    [Theory]
    [InlineData("NaNs")]
    [InlineData("NaN")]
    [InlineData("00:00:NaN")]
    [InlineData("-5s")]
    [InlineData("-1e300s")]
    [InlineData("abc")]
    [InlineData("1x")]
    [InlineData("::")]
    [InlineData("00:00:00:xx")]
    public void UnreadableOrNegativeTimesReadAsZero(string begin)
        => Begin(begin).Should().Be(TimeSpan.Zero);

    [Fact]
    public void AnEndOrDurationPastTheRangeClampsInsteadOfThrowing()
    {
        var segments = ttml.Parse(Document(
            string.Empty,
            "<p begin=\"900000000000s\" dur=\"900000000000s\">a</p><p begin=\"1s\" end=\"1e300s\">b</p><p begin=\"1s\" dur=\"NaNs\">c</p>"));

        segments.Select(segment => segment.End).Should().Equal(TimeSpan.MaxValue, TimeSpan.MaxValue, TimeSpan.FromSeconds(1));
    }

    [Theory]
    [InlineData("9223372036854775807", "5")]
    [InlineData("1000", "9223372036854775807")]
    [InlineData("9223372036854775807", "9223372036854775807")]
    [InlineData("-9223372036854775808", "-9223372036854775808")]
    [InlineData("1000", "-5")]
    public void Json3OverflowsNeverThrowAndClamp(string start, string duration)
    {
        var content = $$"""{"events":[{"tStartMs":{{start}},"dDurationMs":{{duration}},"segs":[{"utf8":"hello"}]}]}""";

        var segments = json3.Parse(content);

        segments.Should().ContainSingle();
        segments[0].Start.Should().BeGreaterThanOrEqualTo(TimeSpan.Zero);
        segments[0].End.Should().BeGreaterThanOrEqualTo(segments[0].Start);
    }

    [Fact]
    public void Json3ClampsTheEndAtTheLongestOffset()
    {
        var segments = json3.Parse("""{"events":[{"tStartMs":1000,"dDurationMs":9223372036854775807,"segs":[{"utf8":"x"}]}]}""");

        segments[0].Start.Should().Be(TimeSpan.FromSeconds(1));
        segments[0].End.Should().Be(TimeSpan.MaxValue);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("\"events\"")]
    [InlineData("null")]
    [InlineData("{\"events\":{}}")]
    [InlineData("{\"events\":[1,\"x\",null,[],{\"tStartMs\":1}]}")]
    [InlineData("{\"events\":[{\"tStartMs\":1,\"segs\":[1,null,\"x\",[]]}]}")]
    [InlineData("{\"events\":[{\"tStartMs\":\"1\",\"segs\":[{\"utf8\":\"x\"}]}]}")]
    [InlineData("{\"events\":[{\"tStartMs\":1.5e400,\"segs\":[{\"utf8\":\"x\"}]}]}")]
    [InlineData("{\"events\":[")]
    public void Json3OfAnyOtherShapeReturnsNoSegmentsAndNeverThrows(string content)
    {
        var act = () => json3.Parse(content);

        act.Should().NotThrow().Which.Should().BeEmpty();
    }

    [Fact]
    public void Json3NestedPastTheReaderDepthReturnsNoSegments()
    {
        var content = "{\"events\":" + new string('[', 5_000) + new string(']', 5_000) + "}";

        json3.Parse(content).Should().BeEmpty();
    }

    [Fact]
    public void ADeeplyNestedTtmlParagraphDoesNotOverflowTheStack()
    {
        const int depth = 20_000;
        var xml = new StringBuilder("<tt xmlns=\"http://www.w3.org/ns/ttml\"><body><div><p begin=\"0s\" end=\"1s\">");
        for (var level = 0; level < depth; level++) xml.Append("<span>");
        xml.Append("deep");
        for (var level = 0; level < depth; level++) xml.Append("</span>");
        xml.Append("</p></div></body></tt>");
        var content = xml.ToString();
        IReadOnlyList<CaptionSegment>? segments = null;
        Exception? failure = null;

        // A 256 KB stack: a recursive walk of 20,000 levels cannot fit, an iterative one needs a few hundred bytes.
        var worker = new Thread(
            () =>
            {
                try
                {
                    segments = new TtmlCaptionParser().Parse(content);
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
            },
            256 * 1024);
        worker.Start();
        worker.Join(TimeSpan.FromSeconds(60)).Should().BeTrue();

        failure.Should().BeNull();
        segments.Should().NotBeNull().And.ContainSingle().Which.Text.Should().Be("deep");
    }

    [Fact]
    public void SubripLongHoursStayExact()
    {
        var srt = new SrtCaptionParser().Parse("1\n00:00:01,000 --> 99:59:59,999\nlong\n");

        srt.Should().ContainSingle().Which.End.Should().Be(new TimeSpan(99, 59, 59) + TimeSpan.FromMilliseconds(999));
    }

    [Fact]
    public void ACueWhoseEndIsBeforeItsBeginReadsItsEndAsTheBegin()
    {
        var segments = ttml.Parse(Document(string.Empty, "<p begin=\"5s\" end=\"2s\">backwards</p>"));

        var segment = segments.Should().ContainSingle().Which;
        segment.Start.Should().Be(TimeSpan.FromSeconds(5));
        segment.End.Should().Be(TimeSpan.FromSeconds(5));
    }

    private TimeSpan Begin(string begin, string attributes = "")
    {
        var segments = ttml.Parse(Document(attributes, $"<p begin=\"{begin}\" end=\"{begin}\">text</p>"));
        segments.Should().ContainSingle();
        return segments[0].Start;
    }

    private static string Document(string attributes, string paragraphs)
        => $"<tt {Namespaces} {attributes}><body><div>{paragraphs}</div></body></tt>";
}
