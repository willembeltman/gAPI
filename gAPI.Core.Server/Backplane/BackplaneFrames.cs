using System.Buffers.Binary;

namespace gAPI.Core.Server.Backplane;

// The Azure Standard broker limits a whole message to 256 KiB. Fragment application frames
// identically on every provider; the receiver never dispatches a partially received frame.
internal sealed class BackplaneFrames
{
    const int HeaderSize = 24;
    const int ChunkSize = 120 * 1024;
    const int MaxFrameSize = 32 * 1024 * 1024;
    readonly Dictionary<(string Sender, Guid Id), Partial> pending = [];
    readonly SemaphoreSlim publishGate = new(1, 1);

    sealed class Partial(int size, DateTime expires)
    {
        public byte[] Buffer { get; } = new byte[size];
        public bool[] Chunks { get; } = new bool[(size + ChunkSize - 1) / ChunkSize];
        public int Received { get; set; }
        public DateTime Expires { get; } = expires;
    }

    public async Task PublishAsync(IBackplaneTransport transport, string? target, byte[] payload, CancellationToken ct)
    {
        if (payload.Length == 0 || payload.Length > MaxFrameSize)
            throw new InvalidDataException("Invalid backplane frame length.");
        await publishGate.WaitAsync(ct);
        try
        {
            var id = Guid.NewGuid();
            for (int offset = 0; offset < payload.Length; offset += ChunkSize)
            {
                var count = Math.Min(ChunkSize, payload.Length - offset);
                var frame = new byte[HeaderSize + count];
                id.TryWriteBytes(frame);
                BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(16), payload.Length);
                BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(20), offset);
                payload.AsSpan(offset, count).CopyTo(frame.AsSpan(HeaderSize));
                await transport.PublishAsync(target, frame, ct);
            }
        }
        finally { publishGate.Release(); }
    }

    public byte[]? Receive(string sender, byte[] frame)
    {
        if (frame.Length <= HeaderSize || frame.Length > HeaderSize + ChunkSize)
            return null;
        Guid id = new(frame.AsSpan(0, 16));
        int size = BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(16));
        int offset = BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(20));
        int count = frame.Length - HeaderSize;
        if (size <= 0 || size > MaxFrameSize || offset < 0 || offset > size - count ||
            offset % ChunkSize != 0 || count != Math.Min(ChunkSize, size - offset))
            return null;
        if (offset == 0 && count == size)
            return frame[HeaderSize..];
        lock (pending)
        {
            var now = DateTime.UtcNow;
            foreach (var key in pending.Where(x => x.Value.Expires <= now).Select(x => x.Key).ToArray())
                pending.Remove(key);
            var keyId = (sender, id);
            if (!pending.TryGetValue(keyId, out var item))
            {
                if (pending.Count >= 64 ||
                    pending.Values.Sum(x => (long)x.Buffer.Length) + size > 64L * 1024 * 1024)
                    return null;
                pending[keyId] = item = new(size, now.AddSeconds(15));
            }
            if (item.Buffer.Length != size)
            {
                pending.Remove(keyId);
                return null;
            }
            var chunk = offset / ChunkSize;
            if (item.Chunks[chunk])
            {
                if (!frame.AsSpan(HeaderSize).SequenceEqual(item.Buffer.AsSpan(offset, count)))
                    pending.Remove(keyId);
                return null;
            }
            frame.AsSpan(HeaderSize).CopyTo(item.Buffer.AsSpan(offset, count));
            item.Chunks[chunk] = true;
            item.Received += count;
            if (item.Received != size) return null;
            pending.Remove(keyId);
            return item.Buffer;
        }
    }
}
