using gAPI.Core.Attributes;
using gAPI.Core.Ids;
using Microsoft.AspNetCore.Http;

namespace gAPI.Example.Shared.Private;

[GenerateBus]
public interface IWssBus
{
    void SendAndForget(string message, CancellationToken ct);
    Task Send(string message, CancellationToken ct);
    Task SendWithList(IAsyncEnumerable<string> test, CancellationToken ct);
    Task<string> InvokeTask(string name, CancellationToken ct);
    Task<string> InvokeTaskWithList(IAsyncEnumerable<string> list, CancellationToken ct);
    IAsyncEnumerable<string> InvokeList(string name, CancellationToken ct);
    IAsyncEnumerable<string> InvokeListWithList(IAsyncEnumerable<string> list, CancellationToken ct);
    Task StartServiceTests(SessionId sessionId, CancellationToken ct);
    void Pong(string v);
    Task DoPing();
    Task<Stream> OpenBinaryStream(bool holdOpen, CancellationToken ct);
    Task<Stream> EchoBinaryStream(Stream input, CancellationToken ct);
    Task<byte[]> EchoBinaryItem(string label, byte[] input, CancellationToken ct);
    Task<byte[]> EchoFormFile(string label, IFormFile file, CancellationToken ct);
    Task<long> FormFileLength(IFormFile? file, CancellationToken ct);
    Task CheckFormFile(IFormFile file, CancellationToken ct);
    IAsyncEnumerable<long> FormFileLengths(IFormFile? file, CancellationToken ct);
    IAsyncEnumerable<ReadOnlyMemory<byte>> EchoBinaryItems(IAsyncEnumerable<ReadOnlyMemory<byte>> input, CancellationToken ct);
    IAsyncEnumerable<ReadOnlyMemory<byte>> VideoFeedTest(CancellationToken ct);
}
