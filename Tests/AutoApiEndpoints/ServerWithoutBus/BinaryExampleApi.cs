using System.IO.Pipelines;
using gAPI.Test.AutoApiEndpoints.Shared;
using gAPI.Example.Shared.ApiPublic;

namespace gAPI.Test.AutoApiEndpoints.Server;

public sealed class BinaryExampleApi
#if WITH_BUS
    (gAPI.Generated.IBusContext busContext)
#endif
    : IBinaryControllerApi, IBinaryMinimalApi
{
    public Task<Stream> OpenBusDownload(bool holdOpen, CancellationToken ct) =>
#if WITH_BUS
        busContext.ApiEndpointBus.ToAny().OpenBinaryStream(holdOpen, ct);
#else
        throw new NotSupportedException("AutoBus is disabled for this server.");
#endif

    public Task<Stream> EchoThroughBus(string tag, Stream input, CancellationToken ct) =>
#if WITH_BUS
        tag == "bus"
            ? busContext.ApiEndpointBus.ToAny().EchoBinaryStream(input, ct)
            : throw new InvalidDataException("Incorrect bus tag.");
#else
        throw new NotSupportedException("AutoBus is disabled for this server.");
#endif

    public Task<byte[]> EchoBytes(byte[] value, CancellationToken ct) => Task.FromResult(value);

    public Task<ReadOnlyMemory<byte>> EchoForm(string tag, ReadOnlyMemory<byte> value, CancellationToken ct) =>
        tag == "form" ? Task.FromResult(value) : throw new InvalidDataException("Incorrect form tag.");

    public async Task<long> CountFormFiles(string tag, IFormFile value, IFormFile? optional, CancellationToken ct)
    {
        if (tag != "multipart" || value.Name != "value" || value.FileName != "sample.bin" || value.ContentType != "application/octet-stream" ||
            (optional != null && (optional.Name != "optional" || optional.FileName != "sample.bin" || optional.ContentType != "application/octet-stream")))
            throw new InvalidDataException("Incorrect multipart form metadata.");

        await using var first = value.OpenReadStream();
        var count = await CountStream(first, ct);
        if (optional is not null)
        {
            await using var second = optional.OpenReadStream();
            count += await CountStream(second, ct);
        }
        return count;
    }

    public Task<long> CountTaggedStream(string tag, Stream input, CancellationToken ct) =>
        tag == "stream" ? CountStream(input, ct) : throw new InvalidDataException("Incorrect stream tag.");

    public async Task<long> CountStream(Stream input, CancellationToken ct)
    {
        var buffer = new byte[32 * 1024];
        long count = 0;
        int read;
        while ((read = await input.ReadAsync(buffer.AsMemory(), ct)) != 0)
            count += read;
        return count;
    }

    public Task<Stream> OpenDownload(bool pauseAfterFirstBlock, CancellationToken ct)
    {
        if (!pauseAfterFirstBlock)
            return Task.FromResult<Stream>(new MemoryStream([0, 17, 255], writable: false));

        var pipe = new Pipe();
        _ = ProduceAsync(pipe.Writer, ct);
        return Task.FromResult(pipe.Reader.AsStream());
    }

    private static async Task ProduceAsync(PipeWriter writer, CancellationToken ct)
    {
        try
        {
            await writer.WriteAsync(new byte[64 * 1024], ct);
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            await writer.CompleteAsync();
        }
    }

    public IAsyncEnumerable<byte[]> EchoItems(IAsyncEnumerable<byte[]> items, CancellationToken ct) => items;
}
