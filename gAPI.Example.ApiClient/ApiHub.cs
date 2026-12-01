using gAPI.Core.Client.Interfaces;
using gAPI.Core.Ids;
using gAPI.Example.Shared.ApiPublic;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace gAPI.Example.ApiServer.Client;

public class ApiHub(
    ILoggerFactory loggerFactory,
    IApiApi mainApi)
    : IApiHub
    , IHostedHubService
{
    private readonly ILogger Logger = loggerFactory.CreateLogger<ApiHub>();
    public TaskCompletionSource<string>? PongResult { get; private set; }

    public async Task OnStartedAsync(ServiceId serviceId, CancellationToken ct)
    {
        _ = StartAllTests(ct);
    }
    public async Task OnStoppedAsync(ServiceId serviceId, CancellationToken ct)
    {
    }

    public async Task OnSubscribedAsync(ServiceId serviceId, ServiceSubscriptionId serviceSubscriptionId, CancellationToken ct)
    {
    }
    public async Task OnUnsubscribedAsync(ServiceId serviceId, ServiceSubscriptionId serviceSubscriptionId, CancellationToken ct)
    {
    }

    public async Task StartAllTests(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        //await Task.Delay(2000);

        for (int i = 0; i < 10; i++)
            await mainApi.InvokeTask("hoi", ct);
        Logger.LogInformation("mainApi - Warmup done");

        for (var y = 0; y < 50; y++)
        {
            var sw2 = Stopwatch.StartNew();

            PongResult = new TaskCompletionSource<string>();

            mainApi.Ping("hoi, dit is een lange zin. of zo.");

            var str = await PongResult.Task.WaitAsync(ct);

            Logger.LogInformation($"mainClient => mainApi - PINGPONG: {sw2.Elapsed.TotalMilliseconds:F3}ms");
        }

        mainApi.SendAndForget("hoi", ct);
        Logger.LogInformation($"mainApi.SendAndForget - {sw.ElapsedMilliseconds}ms");

        await mainApi.Send("hoi", ct);
        Logger.LogInformation("> mainApi.Send");

        var result = await mainApi.InvokeTask("hoi", ct);
        Logger.LogInformation($"> mainApi.InvokeTask - {result} - {sw.ElapsedMilliseconds}ms");

        await mainApi.StartServerTests(sw.Elapsed.TotalMilliseconds, ct);

        Logger.LogInformation($"> mainApi - ALL TESTS SUCCESFULL - {sw.ElapsedMilliseconds}ms");
    }

    public async void SendAndForget(string message, CancellationToken ct)
    {
        Logger.LogInformation($"MainHub.SendAndForget {message}");
    }
    public async Task Send(string message, CancellationToken ct)
    {
        Logger.LogInformation($"MainHub.Send {message}");
    }
    public async IAsyncEnumerable<string> InvokeList(string message, [EnumeratorCancellation] CancellationToken ct)
    {
        Logger.LogInformation($"MainHub.InvokeList {message}");
        yield return "1";
        yield return "2";
        yield return "3";
    }

    public void Ping(string v)
    {
        mainApi.Pong(v);
    }
    public void Pong(string v)
    {
        PongResult?.SetResult(v);
    }
}
