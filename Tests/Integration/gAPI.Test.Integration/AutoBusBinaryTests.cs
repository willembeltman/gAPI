using Microsoft.AspNetCore.Http;
using Xunit;

namespace gAPI.Test.Integration;

[Collection(ExampleFabricCollection.Name)]
public sealed class AutoBusBinaryTests(AutoBusFabricFixture fixture)
{
    [Fact]
    public async Task LargeArraysAndEnumerableItems_RoundTripWithoutChangingItemBoundaries()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        await fixture.GetWssServerAsync(ct);
        var bus = fixture.BusContext.WssBus.ToAny(TimeSpan.FromSeconds(10));
        while (true)
        {
            try
            {
                Assert.Equal("Hoi terug", await bus.InvokeTask("ready", ct));
                break;
            }
            catch (gAPI.Core.Helpers.RemoteException) when (!ct.IsCancellationRequested)
            {
                await Task.Delay(150, ct);
            }
        }

        var bytes = Enumerable.Range(0, 1_100_000).Select(i => (byte)(i % 251)).ToArray();
        Assert.Equal(new byte[] { 1, 2 }, await bus.EchoBinaryItem("bus", [1, 2], ct));
        Assert.Equal(bytes, await bus.EchoBinaryItem("bus", bytes, ct));
        Assert.Empty(await bus.EchoBinaryItem("bus", [], ct));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            bus.EchoBinaryItem("bus", new byte[2 * 1024 * 1024 + 1], ct));

        await using var result = bus.EchoBinaryItems(Inputs(), ct).GetAsyncEnumerator(ct);
        Assert.True(await result.MoveNextAsync());
        Assert.Empty(result.Current.ToArray());
        Assert.True(await result.MoveNextAsync());
        Assert.Equal(bytes, result.Current.ToArray());
        Assert.True(await result.MoveNextAsync());
        Assert.Equal(new byte[] { 43 }, result.Current.ToArray());
        Assert.False(await result.MoveNextAsync());

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Inputs()
        {
            yield return ReadOnlyMemory<byte>.Empty;
            await Task.Yield();
            yield return bytes;
            yield return new byte[] { 43 };
        }
    }

    [Fact]
    public async Task DirectFormFiles_RoundTripMetadataAndContentAcrossPackets()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        await fixture.GetWssServerAsync(ct);
        var bus = fixture.BusContext.WssBus.ToAny(TimeSpan.FromSeconds(10));
        while (true)
        {
            try
            {
                Assert.Equal("Hoi terug", await bus.InvokeTask("ready", ct));
                break;
            }
            catch (gAPI.Core.Helpers.RemoteException) when (!ct.IsCancellationRequested)
            {
                await Task.Delay(150, ct);
            }
        }

        var bytes = Enumerable.Range(0, 1_100_000).Select(i => (byte)(i % 251)).ToArray();
        using var upload = new MemoryStream(bytes);
        var file = CreateFile(upload);
        Assert.Equal(bytes, await bus.EchoFormFile("bus", file, ct));
        Assert.Equal(bytes.LongLength, await bus.FormFileLength(file, ct));
        await bus.CheckFormFile(file, ct);
        await using var lengths = bus.FormFileLengths(file, ct).GetAsyncEnumerator(ct);
        Assert.True(await lengths.MoveNextAsync());
        Assert.Equal(bytes.LongLength, lengths.Current);
        Assert.False(await lengths.MoveNextAsync());

        using var empty = new MemoryStream();
        Assert.Empty(await bus.EchoFormFile("bus", CreateFile(empty), ct));
        Assert.Equal(0L, await bus.FormFileLength(CreateFile(empty), ct));
        Assert.Equal(-1L, await bus.FormFileLength(null, ct));
        await using var nullLengths = bus.FormFileLengths(null, ct).GetAsyncEnumerator(ct);
        Assert.True(await nullLengths.MoveNextAsync());
        Assert.Equal(-1L, nullLengths.Current);
        Assert.False(await nullLengths.MoveNextAsync());

        using var tooLarge = new MemoryStream(new byte[2 * 1024 * 1024 + 1]);
        await Assert.ThrowsAsync<InvalidDataException>(() => bus.FormFileLength(CreateFile(tooLarge), ct));

        static IFormFile CreateFile(MemoryStream stream) => new FormFile(stream, 0, stream.Length, "file", "upload.bin")
        {
            Headers = new HeaderDictionary { ["X-Test"] = "bus" },
            ContentType = "application/octet-stream",
            ContentDisposition = "form-data; name=file; filename=upload.bin"
        };
    }
}
