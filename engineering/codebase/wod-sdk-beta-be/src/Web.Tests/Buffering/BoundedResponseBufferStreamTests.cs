using AwesomeAssertions;
using WoD.Sdk.Beta.Be.Web.Buffering;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.Buffering;

/// <summary>The bounded response buffer: synchronous writes stay synchronous, and a flush reaches the client once buffering ended.</summary>
public sealed class BoundedResponseBufferStreamTests
{
    [Fact]
    public void BufferStream_ShouldWriteSynchronously_WithoutAsyncCalls()
    {
        var inner = new RecordingStream();
        using var stream = new BoundedResponseBufferStream(inner, limit: 4, isStreaming: () => false);

        stream.Write([1, 2], 0, 2);
        stream.PassedThrough.Should().BeFalse();
        stream.Buffer.ToArray().Should().Equal(1, 2);

        stream.Write([3, 4, 5], 0, 3);
        stream.PassedThrough.Should().BeTrue("five bytes pass the limit of four");
        inner.Written.Should().Equal(1, 2, 3, 4, 5);

        stream.Write(new byte[] { 6 }.AsSpan());
        inner.Written.Should().Equal(1, 2, 3, 4, 5, 6);
    }

    [Fact]
    public void BufferStream_ShouldWriteThroughAStreamingBody_WithoutAsyncCalls()
    {
        var inner = new RecordingStream();
        using var stream = new BoundedResponseBufferStream(inner, limit: 1_000, isStreaming: () => true);

        stream.Write([7, 8], 0, 2);

        stream.PassedThrough.Should().BeTrue();
        inner.Written.Should().Equal(7, 8);
    }

    [Fact]
    public async Task BufferStream_ShouldForwardFlush_AfterPassThrough()
    {
        var inner = new RecordingStream(allowAsyncWrites: true);
        using var stream = new BoundedResponseBufferStream(inner, limit: 4, isStreaming: () => false);

        stream.Flush();
        inner.Flushes.Should().Be(0, "nothing reached the client yet, so there is nothing to flush");

        await stream.WriteAsync(new byte[] { 1, 2, 3, 4, 5 });
        stream.PassedThrough.Should().BeTrue();
        stream.Flush();
        inner.Flushes.Should().Be(1);

        await stream.FlushAsync();
        inner.Flushes.Should().Be(2);
    }

    /// <summary>A destination that counts flushes and, unless told otherwise, fails any asynchronous write.</summary>
    private sealed class RecordingStream(bool allowAsyncWrites = false) : Stream
    {
        private readonly MemoryStream _written = new();

        public int Flushes { get; private set; }

        public byte[] Written => _written.ToArray();

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count) => _written.Write(buffer, offset, count);

        public override void Write(ReadOnlySpan<byte> buffer) => _written.Write(buffer);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => allowAsyncWrites ? _written.WriteAsync(buffer, offset, count, cancellationToken) : throw new InvalidOperationException("An asynchronous write was called.");

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            => allowAsyncWrites ? _written.WriteAsync(buffer, cancellationToken) : throw new InvalidOperationException("An asynchronous write was called.");

        public override void Flush() => Flushes++;

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            Flushes++;
            return Task.CompletedTask;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _written.Dispose();
            base.Dispose(disposing);
        }
    }
}
