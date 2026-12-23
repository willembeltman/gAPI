using gAPI.Core.Client.Interfaces;
using gAPI.Core.Ids;
using gAPI.Example.Shared.WssPublic;
using System.Threading.Channels;
using System.Runtime.CompilerServices;

namespace gAPI.Test.AutoWss.Client;

public sealed class WssHub : IWssHub, IHostedHubService
{
    public TaskCompletionSource Subscribed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<string> PongReceived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Channel<Guid?> ReceivedGuids { get; } = Channel.CreateUnbounded<Guid?>();
    public Channel<string> Notifications { get; } = Channel.CreateUnbounded<string>();
    public Channel<string> Sends { get; } = Channel.CreateUnbounded<string>();
    public Channel<string> ListSends { get; } = Channel.CreateUnbounded<string>();
    public Task OnStartedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnStoppedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnSubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct) { Subscribed.TrySetResult(); return Task.CompletedTask; }
    public Task OnUnsubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct) => Task.CompletedTask;
    public void SendAndForget(string message, CancellationToken ct) => Notifications.Writer.TryWrite(message);
    public Task Send(string message, CancellationToken ct) => Sends.Writer.WriteAsync(message, ct).AsTask();
    public async Task SendWithList(IAsyncEnumerable<string> list, CancellationToken ct) { var values = new List<string>(); await foreach(var item in list.WithCancellation(ct)) values.Add(item); await ListSends.Writer.WriteAsync(string.Join(",", values), ct); }
    public async IAsyncEnumerable<string> InvokeList(string name, [EnumeratorCancellation] CancellationToken ct) { yield return "1"; await Task.Yield(); yield return "2"; yield return "3"; }
    public IAsyncEnumerable<string> InvokeListWithList(IAsyncEnumerable<string> list, CancellationToken ct) => list;
    public void Ping(string value) => PongReceived.TrySetResult(value);
    public void Pong(string value) => PongReceived.TrySetResult(value);
    public Task ReceiveNullableGuid(Guid? value, CancellationToken ct) => ReceivedGuids.Writer.WriteAsync(value, ct).AsTask();
}
