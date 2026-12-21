using System.Diagnostics;
using gAPI.Core.Ids;
using gAPI.Core.Server.Interfaces;
using gAPI.Test.Load.Private;
using Microsoft.Extensions.Configuration;

namespace gAPI.Test.Load.Worker;

public sealed class LoadBus(IConfiguration configuration) : ILoadBus, IHostedBusService
{
    public Task OnStartedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnStoppedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnSubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct) => Task.CompletedTask;
    public Task OnUnsubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct) => Task.CompletedTask;

    public Task<string> Echo(string runId, string payload, CancellationToken ct) =>
        Task.FromResult(BuildEcho(runId, payload, ct));

    public Task<string> EchoTimed(string runId, string payload, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var echo = BuildEcho(runId, payload, ct);
        var workerTicks = Stopwatch.GetElapsedTime(started).Ticks;
        return Task.FromResult(FormattableString.Invariant($"{workerTicks:X16}:{echo}"));
    }

    private string BuildEcho(string runId, string payload, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (configuration["LoadTest:RunId"] is not { Length: > 0 } expected ||
            !string.Equals(runId, expected, StringComparison.Ordinal) || payload.Length > 1024)
            throw new InvalidOperationException("Unknown load test run.");
        return "worker:" + payload;
    }
}
