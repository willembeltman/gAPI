using gAPI.Core.Client.Interfaces;
using gAPI.Core.Ids;
using gAPI.Example.Shared.WssPublic;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace gAPI.Test.AutoWss.BackplaneClient;

public sealed class ProbeHub : IWssHub, IHostedHubService
{
    public TaskCompletionSource Subscribed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int subscriptions;
    public int SubscriptionGeneration => Volatile.Read(ref subscriptions);
    public Channel<string> Messages { get; } = Channel.CreateUnbounded<string>();
    public Task OnStartedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnStoppedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnSubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct)
    {
        Interlocked.Increment(ref subscriptions);
        Subscribed.TrySetResult();
        return Task.CompletedTask;
    }
    public Task OnUnsubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct) => Task.CompletedTask;
    public void SendAndForget(string message, CancellationToken ct) => Messages.Writer.TryWrite(message);
    public Task Send(string message, CancellationToken ct) => Messages.Writer.WriteAsync(message, ct).AsTask();
    public void Ping(string value) => Messages.Writer.TryWrite(value);
    public void Pong(string value) => Messages.Writer.TryWrite(value);
    public Task ReceiveNullableGuid(Guid? value, CancellationToken ct) => Task.CompletedTask;

    public async Task SendWithList(IAsyncEnumerable<string> list, CancellationToken ct)
    {
        await foreach (var value in list.WithCancellation(ct))
            await Messages.Writer.WriteAsync(value, ct);
    }
    public async IAsyncEnumerable<string> InvokeListWithList(IAsyncEnumerable<string> list, [EnumeratorCancellation] CancellationToken ct)
    {
        Messages.Writer.TryWrite("duplex-start");
        await foreach (var item in list.WithCancellation(ct))
            yield return item;
    }
    public async IAsyncEnumerable<string> InvokeList(string name, [EnumeratorCancellation] CancellationToken ct)
    {
        Messages.Writer.TryWrite("invoke-" + name);
        if (name.StartsWith("hold-", StringComparison.Ordinal))
        {
            try
            {
                yield return name;
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            finally
            {
                Messages.Writer.TryWrite("cleanup-" + name);
            }
            yield break;
        }
        yield return name;
        await Task.Yield();
        yield return new string('z', 300_000);
        yield return "finished";
    }
}
