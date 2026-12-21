using System.Net.WebSockets;
using gAPI.Core.Helpers;
using Xunit;

namespace gAPI.Test.Integration;

public sealed class WssFrameBufferTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReceivePreservesFragmentsAtTheExactConfiguredLimit(bool useEmptyFinalFragment)
    {
        const int limit = 17_000;
        var payload = Enumerable.Range(0, limit).Select(i => (byte)(i % 251)).ToArray();
        using var buffer = new WssFrameBuffer(limit);
        using var socket = new ScriptedSocket(
            (payload[..7_000], false),
            (payload[7_000..], !useEmptyFinalFragment),
            useEmptyFinalFragment ? ([], true) : ([91], true),
            ([73], true));

        var received = await buffer.ReceiveAsync(socket, CancellationToken.None);
        Assert.Equal(limit, received);
        Assert.Equal(payload, buffer.Written(received).ToArray());

        received = await buffer.ReceiveAsync(socket, CancellationToken.None);
        Assert.Equal(1, received);
        Assert.Equal(new byte[] { useEmptyFinalFragment ? (byte)73 : (byte)91 }, buffer.Written(received).ToArray());
    }

    [Fact]
    public async Task ReceiveRejectsBytesBeyondTheConfiguredLimit()
    {
        using var buffer = new WssFrameBuffer(4_999);
        using var socket = new ScriptedSocket((new byte[5_000], true));

        await Assert.ThrowsAsync<InvalidDataException>(() => buffer.ReceiveAsync(socket, CancellationToken.None).AsTask());
    }

    [Fact]
    public void WriteRespectsLogicalLimitEvenWhenThePoolRentsALargerBucket()
    {
        const int limit = 5_000;
        using var buffer = new WssFrameBuffer(limit);

        Assert.Equal(limit, buffer.PrepareWrite(limit).Length);
        buffer.PrepareWrite(limit).Fill(42);
        Assert.Equal(42, buffer.Written(limit).Span[^1]);
        Assert.Throws<InvalidDataException>(() => buffer.PrepareWrite(limit + 1));
        buffer.ReleaseLarge();

        var small = buffer.PrepareWrite(1);
        small[0] = 71;
        Assert.Equal(new byte[] { 71 }, buffer.Written(1).ToArray());
    }

    private sealed class ScriptedSocket(params (byte[] Bytes, bool IsFinal)[] messages) : WebSocket
    {
        private int index;
        private int consumed;

        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => WebSocketState.Open;
        public override string? SubProtocol => null;

        public override ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> target, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Assert.False(target.IsEmpty);
            var (bytes, isFinal) = messages[index];
            var count = Math.Min(target.Length, bytes.Length - consumed);
            bytes.AsMemory(consumed, count).CopyTo(target);
            consumed += count;
            var ended = consumed == bytes.Length;
            if (ended)
            {
                index++;
                consumed = 0;
            }

            return ValueTask.FromResult(new ValueWebSocketReceiveResult(count, WebSocketMessageType.Binary, ended && isFinal));
        }

        public override void Abort() { }
        public override void Dispose() { }
        public override Task CloseAsync(WebSocketCloseStatus status, string? description, CancellationToken ct) =>
            throw new NotSupportedException();
        public override Task CloseOutputAsync(WebSocketCloseStatus status, string? description, CancellationToken ct) =>
            throw new NotSupportedException();
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken ct) =>
            throw new NotSupportedException();
        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool endOfMessage, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
