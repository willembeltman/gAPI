using gAPI.Core.Ids;
using gAPI.Example.Shared.Private;
using gAPI.Example.Shared.ApiPublic;
using gAPI.Generated;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace gAPI.Example.ApiServer.Server;

public class ApiApi(
    ILoggerFactory loggerFactory,
    IApiBus apiBus,
    IAuthenticationService authenticationService,
    IBusConnection busConnection,
    IBusContext busContext,
    IClientContext clientContext,
    Cache cache)
    : IApiApi
{
    private readonly ILogger Logger = loggerFactory.CreateLogger<ApiApi>();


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

    private async IAsyncEnumerable<string> MyList()
    {
        yield return "1";
        Logger.LogInformation($"MyList - 1");
        yield return "2";
        Logger.LogInformation($"MyList - 2");
        yield return "3";
        Logger.LogInformation($"MyList - 3");
    }
    public async Task StartServerTests(double time, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var sessionId = authenticationService.SessionId;
        var result = string.Empty;

        for (var y = 0; y < 50; y++)
        {
            var sw2 = Stopwatch.StartNew();

            cache.PongResult = new TaskCompletionSource<string>();

            clientContext.ApiHub.ToSession(sessionId).Ping("hoi, dit is een lange zin. of zo.");

            var str = await cache.PongResult.Task.WaitAsync(ct);

            Logger.LogInformation($"mainApi => mainHub PINGPONG: {sw2.Elapsed.TotalMilliseconds:F3}ms");
        }


        // Terug naar client
        clientContext.ApiHub.ToSession(sessionId).SendAndForget("hoi", ct);
        Logger.LogInformation($"MainHub.SendAndForget - {sw.ElapsedMilliseconds}ms");

        await clientContext.ApiHub.ToSession(sessionId).Send("hoi", ct);
        Logger.LogInformation($"MainHub.Send - {sw.ElapsedMilliseconds}ms");

        await foreach (var item in clientContext.ApiHub.ToSession(sessionId).InvokeList("hoi", ct))
        {
            result = item;
            Logger.LogInformation($"MainHub.InvokeList - {item} - {sw.ElapsedMilliseconds}ms");
        }

        // Naar de interne singleton service over de bus - optie 1
        if (busConnection.HostedBusServices?.gAPI_Example_ApiServer_Server_ApiBus != null)
            await busConnection.HostedBusServices.gAPI_Example_ApiServer_Server_ApiBus.DoPing();

        // Naar de interne singleton service over de bus - optie 1
        await apiBus.DoPing();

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
        } // Bij de laatste hangt hij

        result = await busContext.Bus1.ToAny().InvokeTaskWithList(MyList(), ct);
        Logger.LogInformation($"Service1.InvokeTaskWithList - {result} - {sw.ElapsedMilliseconds}ms");

        await foreach (var item in busContext.Bus1.ToAny().InvokeListWithList(MyList(), ct))
        {
            result = item;
            Logger.LogInformation($"Service1.InvokeListWithList - {item} - {sw.ElapsedMilliseconds}ms");
        }

        await busContext.Bus2.ToAny().StartServiceTests(sessionId, "api", ct);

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
        clientContext.ApiHub
            .ToSession(authenticationService.SessionId)
            .Pong(v);
    }
    public void Pong(string v)
    {
        cache.PongResult?.SetResult(v);
    }
}
