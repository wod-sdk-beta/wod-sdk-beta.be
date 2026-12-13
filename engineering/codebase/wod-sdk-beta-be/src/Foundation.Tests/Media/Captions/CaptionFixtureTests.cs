using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Media.Captions;
using WoD.Sdk.Beta.Be.Media.Captions.Parsers;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Media.Captions;

/// <summary>The caption documents consumers feed the parsers (YouTube TTML, SubRip, json3), format detection and registration.</summary>
public sealed class CaptionFixtureTests
{
    /// <summary>Shaped on YouTube's <c>fmt=ttml</c> download: head with styling and layout, clock times, spans, breaks, entities.</summary>
    private const string YouTubeTtml = """
        <?xml version="1.0" encoding="utf-8" ?>
        <tt xml:lang="en" xmlns="http://www.w3.org/ns/ttml" xmlns:tts="http://www.w3.org/ns/ttml#styling" xmlns:ttm="http://www.w3.org/ns/ttml#metadata" xmlns:ttp="http://www.w3.org/ns/ttml#parameter" ttp:timeBase="media" ttp:frameRate="30" ttp:frameRateMultiplier="1000 1001">
          <head>
            <metadata><ttm:title /><ttm:desc /><ttm:copyright /></metadata>
            <styling>
              <style xml:id="s0" tts:textAlign="center" tts:fontSize="100%" tts:color="#FFFFFF" />
              <style xml:id="s1" tts:backgroundColor="#000000" />
            </styling>
            <layout><region xml:id="r0" tts:origin="10% 80%" tts:extent="80% 15%" /></layout>
          </head>
          <body style="s0">
            <div>
              <p begin="00:00:01.360" end="00:00:04.040" region="r0">welcome back to the channel<br />today we are looking at captions</p>
              <p begin="00:00:04.040" end="00:00:06.919"><span style="s1">it&apos;s a &amp; b, &lt;3</span></p>
              <p begin="00:00:06.919" end="00:00:09.280"> </p>
              <p begin="00:00:09.280" dur="2.5s">spaced     out
                 text</p>
              <p begin="1:02:03.000" end="1:02:05.500">one hour in</p>
            </div>
          </body>
        </tt>
        """;

    private const string Srt = """
        1
        00:00:01,000 --> 00:00:03,500
        Hello, <i>world</i>!

        2
        00:00:04,000 --> 00:00:06,250
        Two lines
        second &amp; line

        garbage block without a timing

        3
        01:02:03,456 --> 01:02:05,000
        Long-form hour
        """;

    private const string Json3 = """
        {"wireMagic":"pb3","pens":[{}],"wsWinStyles":[{},{"mhModeHint":2,"juJustifCode":0,"sdScrollDir":3}],"wpWinPositions":[{},{"apPoint":6,"ahHorPos":20,"avVerPos":100,"rcRows":2,"ccCols":40}],
         "events":[
          {"tStartMs":0,"dDurationMs":160000,"id":1,"wpWinPosId":1,"wsWinStyleId":1},
          {"tStartMs":160,"dDurationMs":2110,"wWinId":1,"segs":[{"utf8":"hi","acAsrConf":0},{"utf8":" everyone","tOffsetMs":160,"acAsrConf":0}]},
          {"tStartMs":2270,"dDurationMs":10,"wWinId":1,"aAppend":1,"segs":[{"utf8":"\n"}]},
          {"tStartMs":2280,"dDurationMs":1950,"wWinId":1,"segs":[{"utf8":"a talk\non   models"}]}
         ]}
        """;

    private readonly CompositeCaptionParser parser = new(new VttCaptionParser(), new SrtCaptionParser(), new TtmlCaptionParser(), new Json3CaptionParser());

    [Fact]
    public void YouTubeTtmlReadsEachSpokenCue()
    {
        var segments = new TtmlCaptionParser().Parse(YouTubeTtml);

        segments.Select(segment => segment.Text).Should().Equal(
            "welcome back to the channel today we are looking at captions",
            "it's a & b, <3",
            "spaced out text",
            "one hour in");
        segments[0].Start.Should().Be(TimeSpan.FromMilliseconds(1360));
        segments[0].End.Should().Be(TimeSpan.FromMilliseconds(4040));
        segments[2].Start.Should().Be(TimeSpan.FromMilliseconds(9280));
        segments[2].End.Should().Be(TimeSpan.FromMilliseconds(11_780));
        segments[3].Start.Should().Be(new TimeSpan(1, 2, 3));
    }

    [Fact]
    public void SubripReadsCuesInAnyLineEnding()
    {
        foreach (var content in new[] { Srt, Srt.Replace("\n", "\r\n", StringComparison.Ordinal) })
        {
            var segments = new SrtCaptionParser().Parse(content);

            segments.Select(segment => segment.Text).Should().Equal("Hello, world!", "Two lines second & line", "Long-form hour");
            segments[0].Start.Should().Be(TimeSpan.FromSeconds(1));
            segments[0].End.Should().Be(TimeSpan.FromMilliseconds(3500));
            segments[1].End.Should().Be(TimeSpan.FromMilliseconds(6250));
            segments[2].Start.Should().Be(new TimeSpan(1, 2, 3) + TimeSpan.FromMilliseconds(456));
        }
    }

    [Fact]
    public void Json3KeepsTextBearingEventsAndCollapsesWhitespace()
    {
        var segments = new Json3CaptionParser().Parse(Json3);

        segments.Select(segment => segment.Text).Should().Equal("hi everyone", "a talk on models");
        segments[0].Start.Should().Be(TimeSpan.FromMilliseconds(160));
        segments[0].End.Should().Be(TimeSpan.FromMilliseconds(2270));
        segments[1].Start.Should().Be(TimeSpan.FromMilliseconds(2280));
        segments[1].End.Should().Be(TimeSpan.FromMilliseconds(4230));
    }

    [Theory]
    [InlineData(CaptionFormat.Ttml)]
    [InlineData(CaptionFormat.SubRip)]
    [InlineData(CaptionFormat.YouTubeJson3)]
    public void TheCompositeParserDetectsTheFormatAndReadsTheSameSegments(CaptionFormat format)
    {
        var content = format switch { CaptionFormat.Ttml => YouTubeTtml, CaptionFormat.SubRip => Srt, _ => Json3 };

        parser.TryParse(content, out var detected).Should().BeTrue();

        detected.Should().NotBeEmpty();
        detected.Should().BeEquivalentTo(parser.Parse(content, format));
        parser.Parse(content).Should().BeEquivalentTo(detected);
    }

    [Fact]
    public void TheCompositeParserBuildsATrackAndRefusesAnUnknownDocument()
    {
        var track = parser.ParseTrack(Json3, "en", isAutoGenerated: true);

        track.Language.Should().Be("en");
        track.IsAutoGenerated.Should().BeTrue();
        track.Segments.Should().HaveCount(2);
        parser.TryParse("just some prose", out var none).Should().BeFalse();
        none.Should().BeEmpty();
        parser.Parse("just some prose").Should().BeEmpty();
        ((Action)(() => parser.ParseTrack(Json3, " ", false))).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void AddCaptionParsingRegistersTheCompositeAndEachFormatParser()
    {
        var services = new ServiceCollection();

        services.AddCaptionParsing().AddCaptionParsing();
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<ICaptionParser>().Should().BeOfType<CompositeCaptionParser>();
        provider.GetRequiredService<ITtmlCaptionParser>().Should().BeOfType<TtmlCaptionParser>();
        provider.GetRequiredService<ISrtCaptionParser>().Should().BeOfType<SrtCaptionParser>();
        provider.GetRequiredService<IJson3CaptionParser>().Should().BeOfType<Json3CaptionParser>();
        provider.GetRequiredService<IVttCaptionParser>().Should().BeOfType<VttCaptionParser>();
        provider.GetServices<ICaptionRenderer>().Should().HaveCount(2);
        provider.GetRequiredService<ICaptionParser>().Parse(Json3).Should().HaveCount(2);
    }

    [Theory]
    [InlineData("WEBVTT\n\n00:00:01.000 --> 00:00:02.000\nhi", CaptionFormat.WebVtt)]
    [InlineData("﻿  \r\nWEBVTT - title", CaptionFormat.WebVtt)]
    [InlineData("00:00:01.000 --> 00:00:02.000\nhi", CaptionFormat.WebVtt)]
    [InlineData("1\n00:00:01,000 --> 00:00:02,000\nhi", CaptionFormat.SubRip)]
    [InlineData("{\"events\":[]}", CaptionFormat.YouTubeJson3)]
    [InlineData("  {\"wireMagic\":\"pb3\",\"events\":[{}]}", CaptionFormat.YouTubeJson3)]
    [InlineData("<tt xmlns=\"http://www.w3.org/ns/ttml\"/>", CaptionFormat.Ttml)]
    [InlineData("<?xml version=\"1.0\"?><TT></TT>", CaptionFormat.Ttml)]
    [InlineData("<root xmlns=\"http://www.w3.org/ns/ttml\"/>", CaptionFormat.Ttml)]
    public void TheMapperDetectsTheFormatFromTheLeadingContent(string content, CaptionFormat expected)
    {
        CaptionFormatMapper.TryDetect(content, out var format).Should().BeTrue();

        format.Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n")]
    [InlineData("plain text with no timings")]
    [InlineData("{\"cues\":[]}")]
    [InlineData("<html><body>nope</body></html>")]
    public void TheMapperRefusesWhatItCannotRecognise(string content)
    {
        CaptionFormatMapper.TryDetect(content, out _).Should().BeFalse();
    }

    [Fact]
    public void TheMapperTakesAnyArrowTimingWithoutAHeaderForWebVtt()
    {
        CaptionFormatMapper.TryDetect("1\n00:00:01 --> garbage", out var format).Should().BeTrue();

        format.Should().Be(CaptionFormat.WebVtt);
    }
}
