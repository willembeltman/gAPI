using gAPI.Core.Ids;
using gAPI.Core.Server.Interfaces;
using gAPI.Test.AutoBus.Shared;
namespace gAPI.Test.AutoBus.Client;
public sealed class ClientBus : ITestClientBus, IHostedBusService
{
    public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<string> Ping(string value, CancellationToken ct) => Task.FromResult(value);
    public Task OnStartedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnStoppedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnSubscribedAsync(ServiceId serviceId, ServiceSubscriptionId serviceSubscriptionId, CancellationToken ct) { Ready.TrySetResult(); return Task.CompletedTask; }
    public Task OnUnsubscribedAsync(ServiceId serviceId, ServiceSubscriptionId serviceSubscriptionId, CancellationToken ct) => Task.CompletedTask;
}
