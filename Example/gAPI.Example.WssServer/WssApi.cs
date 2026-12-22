using Microsoft.AspNetCore.Http;
using gAPI.Core.Ids;
using gAPI.Example.Shared.Private;
using gAPI.Example.Shared.WssPublic;
using gAPI.Generated;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace gAPI.Example.WssServer.Server;

public class WssApi(
    ILoggerFactory loggerFactory,
    IWssBus mainBus,
    IAuthenticationService authenticationService,
    IBusConnection busConnection,
    IBusContext busContext,
    IClientContext clientContext)
    : IWssApi
{
    readonly ILogger Logger = loggerFactory.CreateLogger<WssApi>();
    TaskCompletionSource<string>? PongResult;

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
        Task.FromResult(Enumerable.Range(0, Math.Clamp(length, 0, 2_000_000)).Select(i => (byte)i).ToArray());

    public async IAsyncEnumerable<ReadOnlyMemory<byte>> VideoFeedTest([EnumeratorCancellation] CancellationToken ct)
    {
        try
        {
            await foreach (var item in busContext.WssBus.ToAny().VideoFeedTest(ct))
            {
                yield return item;
            }
        }
        finally
        {
            await Task.Delay(TimeSpan.FromSeconds(10));
        }
    }

    private async IAsyncEnumerable<string> MyList()
    {
        yield return "1";
        Logger.LogInformation($"MyList - 1");
        yield return "2";
        Logger.LogInformation($"MyList - 2");
        yield return "3";
        Logger.LogInformation($"MyList - 3");
    }
    public Task<string> GetAuthenticatedUserId(CancellationToken ct) =>
        Task.FromResult(authenticationService.UserId?.Value
            ?? throw new InvalidOperationException("No authenticated user ID."));

    public Task<Guid?> EchoNullableGuid(Guid? value, CancellationToken ct) => Task.FromResult(value);

    public Task SendNullableGuidToClient(Guid? value, CancellationToken ct) =>
        clientContext.WssHub.ToSession(authenticationService.SessionId).ReceiveNullableGuid(value, ct);

    public Task StartHubDisconnectProbe(string probeId, CancellationToken ct)
    {
        if (!Guid.TryParseExact(probeId, "N", out _))
            throw new ArgumentException("Expected a probe ID.", nameof(probeId));

        var hub = clientContext.WssHub.ToSession(authenticationService.SessionId, TimeSpan.FromMinutes(10));
        _ = ObserveAsync();
        return Task.CompletedTask;

        async Task ObserveAsync()
        {
            // The inbound RPC may finish; only the downstream stream is under test.
            using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            try
            {
                await foreach (var _ in hub.InvokeList(probeId, guard.Token))
                {
                }
                Logger.LogWarning("Hub stream probe {ProbeId} ended without cancellation", probeId);
            }
            catch (OperationCanceledException) when (!guard.IsCancellationRequested)
            {
                Logger.LogInformation("Hub stream probe {ProbeId} cancelled on disconnect", probeId);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Hub stream probe {ProbeId} failed", probeId);
            }
        }
    }

    public async Task StartServerTests(double time, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var sessionId = authenticationService.SessionId;

        for (var y = 0; y < 50; y++)
        {
            var sw2 = Stopwatch.StartNew();

            PongResult = new TaskCompletionSource<string>();

            clientContext.WssHub.ToSession(sessionId).Ping("hoi, dit is een lange zin. of zo.");

            var str = await PongResult.Task.WaitAsync(ct);

            Logger.LogInformation($"mainApi => mainHub PINGPONG: {sw2.Elapsed.TotalMilliseconds:F3}ms");
        }


        // Terug naar client
        clientContext.WssHub.ToSession(sessionId).SendAndForget("hoi", ct);
        Logger.LogInformation($"MainHub.SendAndForget - {sw.ElapsedMilliseconds}ms");

        await clientContext.WssHub.ToSession(sessionId).Send("hoi", ct);
        Logger.LogInformation($"MainHub.Send - {sw.ElapsedMilliseconds}ms");

        await clientContext.WssHub.ToSession(sessionId).SendWithList(MyList(), ct);
        Logger.LogInformation($"MainHub.Send - {sw.ElapsedMilliseconds}ms");

        var result = string.Empty;
        await foreach (var item in clientContext.WssHub.ToSession(sessionId).InvokeList("hoi", ct))
        {
            result = item;
            Logger.LogInformation($"MainHub.InvokeList - {item} - {sw.ElapsedMilliseconds}ms");
        }
        await foreach (var item in clientContext.WssHub.ToSession(sessionId).InvokeListWithList(MyList(), ct))
        {
            result = item;
            Logger.LogInformation($"MainHub.InvokeListWithList - {item} - {sw.ElapsedMilliseconds}ms");
        }

        // Naar de interne singleton service over de bus - optie 1
        if (busConnection.HostedBusServices?.gAPI_Example_WssServer_Server_WssBus != null)
            await busConnection.HostedBusServices.gAPI_Example_WssServer_Server_WssBus.DoPing();

        // Naar de interne singleton service over de bus - optie 1
        await mainBus.DoPing();

        busContext.Bus1.ToAny().SendAndForget("hoi", ct);
        Logger.LogInformation($"Service1.SendAndForget - {sw.ElapsedMilliseconds}ms");

        await busContext.Bus1.ToAny().Send("hoi", ct);
        Logger.LogInformation("Service1.Send");

        result = await busContext.Bus1.ToAny().InvokeTask("hoi", ct);
        Logger.LogInformation($"Service1.InvokeTask - {result} - {sw.ElapsedMilliseconds}ms");

        await foreach (var item in busContext.Bus1.ToAny().InvokeList("hoi", ct))
        {
            result = item;
            Logger.LogInformation($"Service1.InvokeList - {item} - {sw.ElapsedMilliseconds}ms");
        }

        result = await busContext.Bus1.ToAny().InvokeTaskWithList(MyList(), ct);
        Logger.LogInformation($"Service1.InvokeTaskWithList - {result} - {sw.ElapsedMilliseconds}ms");

        await foreach (var item in busContext.Bus1.ToAny().InvokeListWithList(MyList(), ct))
        {
            result = item;
            Logger.LogInformation($"Service1.InvokeListWithList - {item} - {sw.ElapsedMilliseconds}ms");
        }

        await busContext.Bus1.ToAny().StartServiceTests(sessionId, "wss", ct);

        Logger.LogInformation($"Bus1 ALL TESTS DONE - {sw.ElapsedMilliseconds}ms");
    }

    public async void SendAndForget(string message, CancellationToken ct)
    {
    }
    public async void SendAndForgetWithList(IAsyncEnumerable<string> list, CancellationToken ct)
    {
        var result = string.Empty;
        await foreach (var item in list)
        {
            result = item;
        }
    }
    public async Task Send(string message, CancellationToken ct)
    {
    }
    public async Task SendWithList(IAsyncEnumerable<string> list, CancellationToken ct)
    {
        var result = string.Empty;
        await foreach (var item in list)
        {
            result = item;
        }
    }
    public async Task<string> InvokeTask(string name, CancellationToken ct)
    {
        return "Hoi terug";
    }
    public async Task<string> InvokeTaskWithList(IAsyncEnumerable<string> list, CancellationToken ct)
    {
        var result = string.Empty;
        await foreach (var item in list)
        {
            result = item;
        }
        return "Hoi terug";
    }
    public async IAsyncEnumerable<string> InvokeList(string name, [EnumeratorCancellation] CancellationToken ct)
    {
        yield return "1";
        yield return "2";
        yield return "3";
    }
    public async IAsyncEnumerable<string> InvokeListWithList(IAsyncEnumerable<string> list, [EnumeratorCancellation] CancellationToken ct)
    {
        var result = string.Empty;
        await foreach (var item in list)
        {
            result = item;
        }

        yield return "1";
        yield return "2";
        yield return "3";
    }

    public void Ping(string v)
    {
        clientContext.WssHub
            .ToSession(authenticationService.SessionId)
            .Pong(v);
    }
    public void Pong(string v)
    {
        PongResult?.SetResult(v);
    }
}
