using System.Buffers;
using System.Net.WebSockets;

namespace gAPI.Core.Helpers;

// One instance belongs to one WebSocket I/O loop. Its memory is valid only until the
// next receive/send or disposal; decoded DTOs must own any bytes passed to other tasks.
internal sealed class WssFrameBuffer(int maximum) : IDisposable
{
    internal const int SmallBufferSize = 4 * 1024;
    private readonly int smallSize = Math.Min(maximum, SmallBufferSize);
    private byte[]? small;
    private byte[]? large;
    private byte[]? limitProbe;

    public Span<byte> PrepareWrite(int length)
    {
        if (length <= 0 || length > maximum)
            throw new InvalidDataException("WebSocket message exceeds its configured size.");

        return EnsureCapacity(length, 0).AsSpan(0, length);
    }

    public ReadOnlyMemory<byte> Written(int length) => (large ?? small!).AsMemory(0, length);

    // -1 represents a close message. Keep the existing close handshake in the caller.
    public async ValueTask<int> ReceiveAsync(WebSocket socket, CancellationToken ct)
    {
        ReleaseLarge();
        if (smallSize <= 0)
            throw new InvalidDataException("WebSocket message limit must be positive.");

        var length = 0;
        var capacity = smallSize;
        while (true)
        {
            ct.ThrowIfCancellationRequested();

            if (length == maximum)
            {
                // A zero-byte final continuation after an exact-limit payload is legal.
                // A non-empty continuation must fail without writing past the legal limit.
                var probe = await socket.ReceiveAsync((limitProbe ??= new byte[1]).AsMemory(), ct);
                if (probe.MessageType == WebSocketMessageType.Close)
                    return -1;
                if (probe.Count != 0)
                    throw new InvalidDataException("WebSocket message exceeds its configured size.");
                if (probe.EndOfMessage)
                    return length;
                continue;
            }

            if (length == capacity)
                capacity = length + Math.Min(length, maximum - length);

            var buffer = EnsureCapacity(capacity, length);
            var result = await socket.ReceiveAsync(buffer.AsMemory(length, capacity - length), ct);
            if (result.MessageType == WebSocketMessageType.Close)
                return -1;
            length += result.Count;
            if (result.EndOfMessage)
                return length;
        }
    }

    private byte[] EnsureCapacity(int capacity, int preserve)
    {
        if (capacity <= smallSize)
            return small ??= new byte[smallSize];

        if (large is { } current && current.Length >= capacity)
            return current;

        var next = ArrayPool<byte>.Shared.Rent(capacity);
        if (preserve != 0)
            (large ?? small!).AsSpan(0, preserve).CopyTo(next);
        ReleaseLarge();
        large = next;
        return next;
    }

    public void ReleaseLarge()
    {
        if (large is { } buffer)
        {
            large = null;
            // Message data (including authentication state) must not leak via the shared pool.
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    public void Dispose() => ReleaseLarge();
}
