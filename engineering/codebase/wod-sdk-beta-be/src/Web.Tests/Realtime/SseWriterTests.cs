using System.Text;
using AwesomeAssertions;
using WoD.Sdk.Beta.Be.Realtime.Sse;

namespace WoD.Sdk.Beta.Be.Web.Tests.Realtime;

/// <summary>The server-sent-events wire framing: field order, multi-line data, and a field that cannot inject a new one.</summary>
public sealed class SseWriterTests
{
    [Fact]
    public async Task Write_ShouldFrameDataAsOneDataLineEndedByABlankLine()
    {
        (await Frame(w => w.WriteAsync(SseEvent.FromData("hello")))).Should().Be("data: hello\n\n");
    }

    [Fact]
    public async Task Write_ShouldSplitMultiLineDataIntoOneDataLinePerLine_WhateverTheLineEnding()
    {
        (await Frame(w => w.WriteAsync(SseEvent.FromData("a\r\nb\rc\nd")))).Should().Be("data: a\ndata: b\ndata: c\ndata: d\n\n");
    }

    [Fact]
    public async Task Write_ShouldEmitNameIdAndRetryBeforeTheData()
    {
        var frame = await Frame(w => w.WriteAsync(new SseEvent { EventName = "tick", Id = "7", Retry = 1500, Data = "{}" }));

        frame.Should().Be("event: tick\nid: 7\nretry: 1500\ndata: {}\n\n");
    }

    [Fact]
    public async Task Write_ShouldFrameAKeepAliveAsACommentWithNoDataLine()
    {
        (await Frame(w => w.WriteCommentAsync())).Should().Be(": keep-alive\n\n");
    }

    [Fact]
    public async Task Write_ShouldNotLetANameOrIdSmuggleInAnotherField()
    {
        var frame = await Frame(w => w.WriteAsync(new SseEvent { EventName = "a\nevent: evil", Id = "1\r\ndata: forged", Data = "x" }));

        frame.Split('\n').Should().Equal("event: a event: evil", "id: 1  data: forged", "data: x", "", "");
    }

    [Fact]
    public async Task WriteData_ShouldSerializeTheValueAsJson_UnderAnOptionalEventName()
    {
        (await Frame(w => w.WriteDataAsync("hi"))).Should().Be("data: \"hi\"\n\n");
        (await Frame(w => w.WriteDataAsync("greeting", "hi"))).Should().Be("event: greeting\ndata: \"hi\"\n\n");
    }

    [Fact]
    public async Task Write_ShouldFlushEveryFrame_SoAnIdleStreamStillDelivers()
    {
        var stream = new FlushCountingStream();

        var writer = new SseWriter(stream);
        await writer.WriteAsync(SseEvent.FromData("a"));
        await writer.WriteAsync(SseEvent.FromData("b"));

        stream.Flushes.Should().Be(2);
    }

    [Fact]
    public async Task Writer_ShouldRefuseANullStreamOrEvent()
    {
        Action noStream = () => _ = new SseWriter(null!);
        noStream.Should().Throw<ArgumentNullException>();
        await new SseWriter(new MemoryStream()).Invoking(w => w.WriteAsync(null!)).Should().ThrowAsync<ArgumentNullException>();
    }

    private static async Task<string> Frame(Func<SseWriter, Task> write)
    {
        using var stream = new MemoryStream();
        await write(new SseWriter(stream));
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private sealed class FlushCountingStream : MemoryStream
    {
        public int Flushes { get; private set; }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            Flushes++;
            return base.FlushAsync(cancellationToken);
        }
    }
}
