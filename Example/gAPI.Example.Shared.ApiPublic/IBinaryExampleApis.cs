using gAPI.Core.Attributes;
using Microsoft.AspNetCore.Http;

namespace gAPI.Example.Shared.ApiPublic;

[GenerateApi]
public interface IBinaryControllerApi
{
    Task<byte[]> EchoBytes(byte[] value, CancellationToken ct);
    Task<ReadOnlyMemory<byte>> EchoForm(string tag, ReadOnlyMemory<byte> value, CancellationToken ct);
    Task<long> CountFormFiles(string tag, IFormFile value, IFormFile? optional, CancellationToken ct);
    Task<long> CountStream(Stream input, CancellationToken ct);
    Task<long> CountTaggedStream(string tag, Stream input, CancellationToken ct);
    Task<Stream> OpenDownload(bool pauseAfterFirstBlock, CancellationToken ct);
    Task<Stream> OpenBusDownload(bool holdOpen, CancellationToken ct);
    Task<Stream> EchoThroughBus(string tag, Stream input, CancellationToken ct);
    IAsyncEnumerable<byte[]> EchoItems(IAsyncEnumerable<byte[]> items, CancellationToken ct);
}

[GenerateMinimalApi]
public interface IBinaryMinimalApi
{
    Task<byte[]> EchoBytes(byte[] value, CancellationToken ct);
    Task<ReadOnlyMemory<byte>> EchoForm(string tag, ReadOnlyMemory<byte> value, CancellationToken ct);
    Task<long> CountFormFiles(string tag, IFormFile value, IFormFile? optional, CancellationToken ct);
    Task<long> CountStream(Stream input, CancellationToken ct);
    Task<long> CountTaggedStream(string tag, Stream input, CancellationToken ct);
    Task<Stream> OpenDownload(bool pauseAfterFirstBlock, CancellationToken ct);
    Task<Stream> OpenBusDownload(bool holdOpen, CancellationToken ct);
    Task<Stream> EchoThroughBus(string tag, Stream input, CancellationToken ct);
    IAsyncEnumerable<byte[]> EchoItems(IAsyncEnumerable<byte[]> items, CancellationToken ct);
}
