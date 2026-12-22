using gAPI.Core.Attributes;
using Microsoft.AspNetCore.Http;

namespace gAPI.Example.Shared.WssPublic;

[GenerateApi]
public interface IWssApi
{
    [IsAuthorized]
    Task<string> GetAuthenticatedUserId(CancellationToken ct);

    [IsAuthorized]
    Task<Guid?> EchoNullableGuid(Guid? value, CancellationToken ct);

    [IsAuthorized]
    Task SendNullableGuidToClient(Guid? value, CancellationToken ct);

    [IsAuthorized]
    Task StartHubDisconnectProbe(string probeId, CancellationToken ct);

    Task StartServerTests(double time, CancellationToken ct);

    void SendAndForget(string message, CancellationToken ct);
    Task Send(string message, CancellationToken ct);
    Task SendWithList(IAsyncEnumerable<string> list, CancellationToken ct);
    Task<string> InvokeTask(string name, CancellationToken ct);
    Task<string> InvokeTaskWithList(IAsyncEnumerable<string> list, CancellationToken ct);
    IAsyncEnumerable<string> InvokeList(string name, CancellationToken ct);
    IAsyncEnumerable<string> InvokeListWithList(IAsyncEnumerable<string> list, CancellationToken ct);
    IAsyncEnumerable<byte[]> EchoBinaryItems(IAsyncEnumerable<byte[]> values, CancellationToken ct);
    Task<byte[]> EchoBytes(int tag, byte[] value, int length, CancellationToken ct);
    Task<long> CountStream(Stream source, CancellationToken ct);
    Task<byte[]> EchoFormFile(string marker, IFormFile file, byte[] extra, CancellationToken ct);
    Task<long?> NullableFormFileLength(IFormFile? file, CancellationToken ct);
    Task SendFormFile(IFormFile file, CancellationToken ct);
    Task<Stream> DownloadStream(int length, CancellationToken ct);
    Task<byte[]> DownloadBytes(int length, CancellationToken ct);
    void Ping(string v);
    void Pong(string v);
    IAsyncEnumerable<ReadOnlyMemory<byte>> VideoFeedTest(CancellationToken ct);
}
