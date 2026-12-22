using gAPI.Core.Server.Serializers;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace gAPI.Test.WssWithoutFabric;

public class FormFilePayloadChunksTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(5000)]
    [InlineData(500000)]
    public async Task RoundTripAndLimitValidation(int length)
    {
        const int package = 4096;
        var bytes = new byte[length];
        new Random(42).NextBytes(bytes);
        using var source = new MemoryStream(bytes);
        var file = new FormFile(source, 0, bytes.Length, "file", "test.bin")
        {
            Headers = new HeaderDictionary(),
            ContentType = "application/octet-stream",
            ContentDisposition = "form-data; name=file; filename=test.bin"
        };
        file.Headers["X-Metadata"] = "value";
        List<ReadOnlyMemory<byte>> packets = [];
        await foreach (var packet in FormFilePayloadChunks.Encode(file, package, length, default))
            packets.Add(packet.ToArray());
        Assert.All(packets, packet => Assert.InRange(packet.Length, 1, package - 1024));
        var restored = Assert.IsAssignableFrom<IFormFile>(await FormFilePayloadChunks.Decode(Enumerate(packets), package, length, default));
        Assert.Equal(file.FileName, restored.FileName);
        Assert.Equal(file.ContentType, restored.ContentType);
        Assert.Equal("value", restored.Headers["X-Metadata"].ToString());
        using var result = new MemoryStream();
        await restored.CopyToAsync(result);
        Assert.Equal(bytes, result.ToArray());

        if (length > 0)
        {
            Assert.Throws<InvalidDataException>(() => FormFilePayloadChunks.EnsureFileSize(file, length - 1));
            await Assert.ThrowsAsync<InvalidDataException>(() => FormFilePayloadChunks.Decode(Enumerate(packets), package, length - 1, default));
            await Assert.ThrowsAsync<EndOfStreamException>(() => FormFilePayloadChunks.Decode(Enumerate(packets.Take(packets.Count - 1)), package, length, default));
        }
    }

    [Fact]
    public async Task NullIsDistinctFromEmptyAndCancellationIsObserved()
    {
        var packets = new List<ReadOnlyMemory<byte>>();
        await foreach (var packet in FormFilePayloadChunks.Encode(null, 4096, 10, default))
            packets.Add(packet.ToArray());
        Assert.Null(await FormFilePayloadChunks.Decode(Enumerate(packets), 4096, 10, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => FormFilePayloadChunks.Decode(Enumerate(packets.Append(new ReadOnlyMemory<byte>([1]))), 4096, 10, default));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in FormFilePayloadChunks.Encode(null, 4096, 10, cts.Token)) { }
        });
    }

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> Enumerate(IEnumerable<ReadOnlyMemory<byte>> packets)
    {
        foreach (var packet in packets)
        {
            await Task.Yield();
            yield return packet;
        }
    }
}
