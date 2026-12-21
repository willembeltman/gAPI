using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace gAPI.Core.Helpers;

/// <summary>Splits logical binary items into bounded packets for the RPC streaming layer.</summary>
public static class BinaryPayloadChunks
{
    public const int DefaultMaxItemBytes = 64 * 1024 * 1024;
    // SSE adds its own envelope (and may encode the bytes); stay well below the transport limit.
    public const int DefaultSsePackageBudget = 32 * 1024;
    public const int DefaultStreamChunkBytes = 511 * 1024;
    private const int LengthBytes = sizeof(int);

    /// <summary>
    /// The first packet contains the little-endian item length followed by data.
    /// Continuations only contain data. An empty item still produces a length packet.
    /// </summary>
    public static IEnumerable<ReadOnlyMemory<byte>> SplitItem(
        ReadOnlyMemory<byte> value, int maxPacketBytes, int maxItemBytes = DefaultMaxItemBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPacketBytes, LengthBytes + 1);
        ArgumentOutOfRangeException.ThrowIfNegative(maxItemBytes);
        if (value.Length > maxItemBytes)
            throw new InvalidDataException("The binary item is larger than the configured item limit. Use a Stream for larger transfers.");

        var initialBytes = Math.Min(value.Length, maxPacketBytes - LengthBytes);
        var first = new byte[LengthBytes + initialBytes];
        BinaryPrimitives.WriteInt32LittleEndian(first, value.Length);
        value.Span[..initialBytes].CopyTo(first.AsSpan(LengthBytes));
        yield return first;

        for (var written = initialBytes; written < value.Length;)
        {
            var count = Math.Min(value.Length - written, maxPacketBytes);
            yield return value.Slice(written, count);
            written += count;
        }
    }

    /// <summary>Collects one bounded array per logical item, never one array for the whole sequence.</summary>
    public static async IAsyncEnumerable<byte[]> JoinItems(
        IAsyncEnumerable<ReadOnlyMemory<byte>> packets,
        int maxPacketBytes,
        int maxItemBytes = DefaultMaxItemBytes,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packets);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPacketBytes, LengthBytes + 1);
        ArgumentOutOfRangeException.ThrowIfNegative(maxItemBytes);

        byte[]? item = null;
        var written = 0;
        await foreach (var packet in packets.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (packet.IsEmpty || packet.Length > maxPacketBytes)
                throw new InvalidDataException("Invalid binary packet length.");

            var content = packet;
            if (item is null)
            {
                if (packet.Length < LengthBytes)
                    throw new InvalidDataException("The binary item length is missing.");

                var length = BinaryPrimitives.ReadInt32LittleEndian(packet.Span);
                content = packet[LengthBytes..];
                if (length < 0 || length > maxItemBytes || content.Length > length)
                    throw new InvalidDataException("Invalid binary item length.");

                item = length == 0 ? [] : GC.AllocateUninitializedArray<byte>(length);
                written = 0;
            }

            if (content.Length > item.Length - written)
                throw new InvalidDataException("The binary packet exceeds its item length.");
            content.CopyTo(item.AsMemory(written));
            written += content.Length;
            if (written == item.Length)
            {
                var complete = item;
                item = null;
                yield return complete;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (item is not null)
            throw new EndOfStreamException("The binary item ended before reaching its declared length.");
    }

    // Reserve room for routing and the WSS streaming packet envelope.
    public static void EnsureItemSize(int length, int maxItemBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxItemBytes);
        if (length > maxItemBytes)
            throw new InvalidDataException("The binary item is larger than the configured item limit. Use a Stream for larger transfers.");
    }

    public static async IAsyncEnumerable<ReadOnlyMemory<byte>> EncodeSingle(
        ReadOnlyMemory<byte> value, int maxPackageBytes, int maxItemBytes,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        foreach (var packet in SplitItem(value, PacketBudget(maxPackageBytes), maxItemBytes))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return packet;
        }
    }

    public static async Task<byte[]> ReadSingle(IAsyncEnumerable<ReadOnlyMemory<byte>> packets,
        int maxPacketBytes, int maxItemBytes, CancellationToken cancellationToken)
    {
        await using var items = JoinItems(packets, maxPacketBytes, maxItemBytes, cancellationToken).GetAsyncEnumerator(cancellationToken);
        if (!await items.MoveNextAsync().ConfigureAwait(false))
            throw new EndOfStreamException("The binary argument was not received.");
        var value = items.Current;
        if (await items.MoveNextAsync().ConfigureAwait(false))
            throw new InvalidDataException("A single binary argument contained multiple items.");
        return value;
    }

    public static ReadOnlyMemory<byte> CopyPacket(PooledBuffer packet) => packet.ReadOnlySpan.ToArray();

    public static async IAsyncEnumerable<ReadOnlyMemory<byte>> EncodeItems<T>(
        IAsyncEnumerable<T> items, Func<T, ReadOnlyMemory<byte>> asMemory, int maxPackageBytes, int maxItemBytes,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var item in items.WithCancellation(cancellationToken).ConfigureAwait(false))
            foreach (var packet in SplitItem(asMemory(item), PacketBudget(maxPackageBytes), maxItemBytes))
                yield return packet;
    }

    public static async IAsyncEnumerable<ReadOnlyMemory<byte>> JoinMemoryItems(
        IAsyncEnumerable<ReadOnlyMemory<byte>> packets, int maxPacketBytes, int maxItemBytes,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var item in JoinItems(packets, maxPacketBytes, maxItemBytes, cancellationToken).ConfigureAwait(false))
            yield return item;
    }

    public static int PacketBudget(int maxPackageBytes) =>
        maxPackageBytes > 1024 + LengthBytes ? maxPackageBytes - 1024 : Math.Max(LengthBytes + 1, maxPackageBytes / 2);

    public static int StreamPacketBudget(int maxPackageBytes, int streamChunkBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(streamChunkBytes);
        return Math.Min(streamChunkBytes, PacketBudget(maxPackageBytes));
    }

    public static IEnumerable<PooledBuffer> PackItem(ReadOnlyMemory<byte> value, int maxPackageBytes, int maxItemBytes)
    {
        foreach (var packet in SplitItem(value, PacketBudget(maxPackageBytes), maxItemBytes))
            yield return PooledBuffer.CopyFrom(packet.Span);
    }

    public static IAsyncEnumerable<byte[]> JoinPooledItems(
        IAsyncEnumerable<PooledBuffer> packets, int maxPackageBytes, int maxItemBytes, CancellationToken cancellationToken) =>
        JoinItems(ReadPackets(packets, cancellationToken), maxPackageBytes, maxItemBytes, cancellationToken);

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadPackets(
        IAsyncEnumerable<PooledBuffer> packets, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var packet in packets.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            using (packet)
                yield return packet.ReadOnlyMemory;
        }
    }

    /// <summary>Reads one bounded block at a time; the caller owns the source stream.</summary>
    public static async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadStream(
        Stream source, int maxPacketBytes,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPacketBytes);

        var buffer = new byte[maxPacketBytes];
        for (;;)
        {
            var read = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0)
                yield break;

            // This block is valid until the consumer requests the next one.
            yield return buffer.AsMemory(0, read);
        }
    }
}