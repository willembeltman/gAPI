using gAPI.Test.AutoApiEndpoints.Shared;
using gAPI.Core.Ids;
using gAPI.Core.Server.Interfaces;
using gAPI.Core.Helpers;
using System.Runtime.CompilerServices;

namespace gAPI.Test.AutoApiEndpoints.Bus;

public sealed class ApiEndpointBus : IApiEndpointBus, IHostedBusService
{
    public Task OnStartedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnStoppedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnSubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct) { Console.WriteLine("BUS SUBSCRIBED"); return Task.CompletedTask; }
    public Task OnUnsubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct) => Task.CompletedTask;
    public Task<int> GetProcessId(CancellationToken ct) => Task.FromResult(Environment.ProcessId);
    public Task<Stream> EchoBinaryStream(Stream input, CancellationToken ct) => Task.FromResult(input);
    public Task<Stream> OpenBinaryStream(bool holdOpen, CancellationToken ct) => Task.FromResult<Stream>(new BinaryReadStream(Produce(holdOpen, ct)));
    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> Produce(bool holdOpen, [EnumeratorCancellation] CancellationToken ct)
    {
        yield return new byte[] { 5, 0, 255, 17 };
        if (holdOpen) await Task.Delay(Timeout.InfiniteTimeSpan, ct);
    }
}
