using gAPI.Example.Shared.ApiPublic;
using gAPI.Generated;
using System.Runtime.CompilerServices;

namespace gAPI.Test.AutoApiEndpoints.Server;

public class ApiApi(
    IAuthenticationService authenticationService,
    IClientContext clientContext,
    Cache cache)
    : IApiApi
{
    public async IAsyncEnumerable<ReadOnlyMemory<byte>> EchoUpload(
        IAsyncEnumerable<ReadOnlyMemory<byte>> chunks, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var chunk in chunks.WithCancellation(ct))
            yield return chunk;
    }

    public async Task<int> SumUpload(int initial, IAsyncEnumerable<int> values, CancellationToken ct)
    {
        await foreach (var value in values.WithCancellation(ct))
            initial += value;
        return initial;
    }

    // Same hub calls as the example, checked rather than only logged.
    public async Task StartServerTests(double time, CancellationToken ct)
    {
        if (await cache.ServerFireAndForget.Task.WaitAsync(ct) != "hoi" || await cache.ServerTask.Task.WaitAsync(ct) != "hoi")
            throw new InvalidDataException("Client send methods did not reach the server.");
        var hub = clientContext.ApiHub.ToSession(authenticationService.SessionId);
        cache.PongResult = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.Ping("server-ping");
        if (await cache.PongResult.Task.WaitAsync(ct) != "server-ping")
            throw new InvalidDataException("Server to hub ping returned the wrong value.");
        hub.SendAndForget("server-fire-and-forget", ct);
        await hub.Send("server-task", ct);
        var values = new List<string>();
        await foreach (var item in hub.InvokeList("server-stream", ct)) values.Add(item);
        if (!values.SequenceEqual(new[] { "1", "2", "3" }))
            throw new InvalidDataException("Server to hub stream did not roundtrip.");
    }

    public void SendAndForget(string message, CancellationToken ct) => cache.ServerFireAndForget.TrySetResult(message);
    public Task Send(string message, CancellationToken ct) { cache.ServerTask.TrySetResult(message); return Task.CompletedTask; }
    public Task<string> InvokeTask(string name, CancellationToken ct) => Task.FromResult("Hoi terug");

    public void Ping(string v)
    {
        clientContext.ApiHub
            .ToSession(authenticationService.SessionId)
            .Pong(v);
    }
    public void Pong(string v)
    {
        cache.PongResult?.SetResult(v);
    }
}
