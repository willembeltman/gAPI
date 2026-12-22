using Microsoft.AspNetCore.Http;
using System.Runtime.CompilerServices;
using gAPI.Example.Shared.WssPublic;
using gAPI.Generated;

namespace gAPI.Test.WssWithoutFabric;

public sealed class StandaloneWssApi(IAuthenticationService auth, IClientContext clients) : IWssApi
{
    public Task<string> GetAuthenticatedUserId(CancellationToken ct) =>
        Task.FromResult(auth.UserId?.Value ?? throw new InvalidOperationException("No authenticated user."));

    public Task<string> InvokeTask(string name, CancellationToken ct) => Task.FromResult(name);

    public Task<Guid?> EchoNullableGuid(Guid? value, CancellationToken ct) => Task.FromResult(value);

    public Task SendNullableGuidToClient(Guid? value, CancellationToken ct) =>
        clients.WssHub.ToSession(auth.SessionId).ReceiveNullableGuid(value, ct);

    public async IAsyncEnumerable<string> InvokeList(string name, [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var item in new[] { "1", "2", "3" })
        {
            ct.ThrowIfCancellationRequested();
            yield return item;
        }
    }

    public void Ping(string value) => clients.WssHub.ToSession(auth.SessionId).Pong(value);

    // Reuse the example's generated client contract; the standalone test exercises
    // only the methods above and must not silently use the example's worker/bus.
    public Task StartServerTests(double time, CancellationToken ct) => throw new NotSupportedException();
    public void SendAndForget(string message, CancellationToken ct) => throw new NotSupportedException();
    public Task Send(string message, CancellationToken ct) => throw new NotSupportedException();
    public Task SendWithList(IAsyncEnumerable<string> list, CancellationToken ct) => throw new NotSupportedException();
    public Task<string> InvokeTaskWithList(IAsyncEnumerable<string> list, CancellationToken ct) => throw new NotSupportedException();
    public IAsyncEnumerable<string> InvokeListWithList(IAsyncEnumerable<string> list, CancellationToken ct) => throw new NotSupportedException();
    public void Pong(string value) => throw new NotSupportedException();
    public IAsyncEnumerable<byte[]> EchoBinaryItems(IAsyncEnumerable<byte[]> values, CancellationToken ct) => values;

    public Task<byte[]> EchoBytes(int tag, byte[] value, int length, CancellationToken ct) =>
        tag == 42 && value.Length == length ? Task.FromResult(value) : throw new InvalidDataException("Binary argument metadata changed.");

    public async Task<byte[]> EchoFormFile(string marker, IFormFile file, byte[] extra, CancellationToken ct)
    {
        if (marker != "upload" || !extra.SequenceEqual(new byte[] { 1, 2, 3 }) ||
            file.Name != "file" || file.FileName != "large.bin" || file.ContentType != "application/octet-stream" ||
            file.Headers["X-Form-Test"].ToString() != "metadata")
            throw new InvalidDataException("Form file metadata or adjacent arguments changed.");
        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        return buffer.ToArray();
    }

    public Task<long?> NullableFormFileLength(IFormFile? file, CancellationToken ct) => Task.FromResult(file?.Length);

    public async Task SendFormFile(IFormFile file, CancellationToken ct)
    {
        await using var stream = file.OpenReadStream();
        if (await CountStream(stream, ct) != file.Length)
            throw new InvalidDataException("Form file length changed.");
    }

    public async Task<long> CountStream(Stream source, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        long count = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) != 0)
            count += read;
        return count;
    }

    public async Task<Stream> DownloadStream(int length, CancellationToken ct) =>
        new MemoryStream(await DownloadBytes(length, ct), writable: false);

    public Task<byte[]> DownloadBytes(int length, CancellationToken ct) =>
        Task.FromResult(Enumerable.Range(0, length).Select(i => (byte)i).ToArray());

    public async IAsyncEnumerable<ReadOnlyMemory<byte>> VideoFeedTest([EnumeratorCancellation] CancellationToken ct)
    {
        yield return ReadOnlyMemory<byte>.Empty;
        yield return await DownloadBytes(1_100_000, ct);
        yield return new byte[] { 33, 99 };
    }
    public Task StartHubDisconnectProbe(string probeId, CancellationToken ct) => throw new NotSupportedException();
}
