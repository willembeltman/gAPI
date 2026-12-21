using gAPI.Core.Helpers;
using Xunit;

namespace gAPI.Test.WssWithoutFabric;

public class BinaryPayloadChunksTests
{
    [Fact]
    public async Task FragmentsRoundTripWithoutChangingItemBoundaries()
    {
        byte[][] values = [[], [9], Enumerable.Range(0, 400).Select(i => (byte)i).ToArray(), [5, 6]];
        var packets = values.SelectMany(value => BinaryPayloadChunks.SplitItem(value, 31, 400)).ToArray();
        Assert.All(packets, packet => Assert.InRange(packet.Length, 1, 31));

        var result = new List<byte[]>();
        await foreach (var item in BinaryPayloadChunks.JoinItems(AsAsync(packets), 31, 400))
            result.Add(item);

        Assert.Equal(values.Length, result.Count);
        for (var i = 0; i < values.Length; i++)
            Assert.Equal(values[i], result[i]);
    }

    [Fact]
    public async Task RejectsOversizeItemsOnBothEndsAndDetectsTruncation()
    {
        Assert.Throws<InvalidDataException>(() => BinaryPayloadChunks.SplitItem(new byte[101], 20, 100).ToArray());
        var packets = BinaryPayloadChunks.SplitItem(new byte[101], 20, 101).ToArray();

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in BinaryPayloadChunks.JoinItems(AsAsync(packets), 20, 100)) { }
        });
        await Assert.ThrowsAsync<EndOfStreamException>(async () =>
        {
            await foreach (var _ in BinaryPayloadChunks.JoinItems(AsAsync(packets[..^1]), 20, 101)) { }
        });
    }

    [Fact]
    public async Task ReadsNextStreamBlockOnlyOnDemand()
    {
        Assert.Equal(32 * 1024, BinaryPayloadChunks.StreamPacketBudget(512 * 1024, 32 * 1024));
        Assert.Equal(511 * 1024, BinaryPayloadChunks.StreamPacketBudget(512 * 1024, BinaryPayloadChunks.DefaultStreamChunkBytes));
        Assert.True(BinaryPayloadChunks.StreamPacketBudget(512 * 1024, 8 * 1024 * 1024) < 512 * 1024);
        await using var source = new MemoryStream(new byte[1_000]);
        await using var chunks = BinaryPayloadChunks.ReadStream(source, 32).GetAsyncEnumerator();
        Assert.True(await chunks.MoveNextAsync());
        Assert.Equal(32, chunks.Current.Length);
        Assert.Equal(32, source.Position);
        Assert.True(await chunks.MoveNextAsync());
        Assert.Equal(64, source.Position);
    }

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> AsAsync(IEnumerable<ReadOnlyMemory<byte>> packets)
    {
        foreach (var packet in packets)
        {
            await Task.Yield();
            yield return packet;
        }
    }
}