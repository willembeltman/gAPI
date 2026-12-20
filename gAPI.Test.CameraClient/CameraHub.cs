using gAPI.Core.Client.Interfaces;
using gAPI.Core.Ids;
using gAPI.Test.CameraContracts;
using System.Runtime.CompilerServices;

namespace gAPI.Test.CameraClient;

public sealed class CameraHub(
    ICameraApi api,
    ClientState state,
    IHostApplicationLifetime lifetime,
    IConfiguration configuration)
    : ICameraHub, IHostedHubService
{
    public Task OnStartedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnStoppedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnUnsubscribedAsync(ServiceId serviceId, ServiceSubscriptionId id, CancellationToken ct) => Task.CompletedTask;

    public async Task OnSubscribedAsync(ServiceId serviceId, ServiceSubscriptionId id, CancellationToken ct)
    {
        try { await api.StartFeed(ct); }
        catch (Exception ex) { state.CallError = ex.GetType().FullName; }
    }


    public IAsyncEnumerable<ReadOnlyMemory<byte>> GetCameraFeed(CancellationToken ct)
        => Feed(ct, lifetime.ApplicationStopping);

    private async IAsyncEnumerable<ReadOnlyMemory<byte>> Feed([EnumeratorCancellation] CancellationToken requestToken, CancellationToken serviceToken)
    {
        state.StartedAt = DateTimeOffset.UtcNow;
        using var feedTimeout = new CancellationTokenSource();
        var mode = configuration["CameraTestMode"];
        if (mode == "cancel") feedTimeout.CancelAfter(TimeSpan.FromSeconds(11));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(requestToken, serviceToken, feedTimeout.Token);
        try
        {
            while (true)
            {
                var delay = mode == "silent-after-two" && state.Frames == 2
                    ? Timeout.InfiniteTimeSpan
                    : TimeSpan.FromSeconds(5);
                await Task.Delay(delay, linked.Token);
                state.Frames++;
                if (state.Frames == 1) state.FirstAt = DateTimeOffset.UtcNow;
                if (state.Frames == 2) state.SecondAt = DateTimeOffset.UtcNow;
                yield return new byte[] { (byte)state.Frames };
            }
        }
        finally { if (feedTimeout.IsCancellationRequested) state.CanceledAt = DateTimeOffset.UtcNow; }
    }
}