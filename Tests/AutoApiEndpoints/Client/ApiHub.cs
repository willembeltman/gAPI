using gAPI.Core.Client.Interfaces;
using gAPI.Core.Ids;
using gAPI.Test.AutoApiEndpoints.Shared;
using gAPI.Example.Shared.ApiPublic;
using System.Runtime.CompilerServices;

namespace gAPI.Test.AutoApiEndpoints.Client;

public sealed class ApiHub(IApiApi api) : IApiHub, IHostedHubService
{
    public TaskCompletionSource<string> PongResult { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<string> FireAndForgetResult { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<string> TaskResult { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task OnStartedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnStoppedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnSubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct) => Task.CompletedTask;
    public Task OnUnsubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct) => Task.CompletedTask;
    public void SendAndForget(string message, CancellationToken ct) => FireAndForgetResult.TrySetResult(message);
    public Task Send(string message, CancellationToken ct) { TaskResult.TrySetResult(message); return Task.CompletedTask; }
    public async IAsyncEnumerable<string> InvokeList(string name, [EnumeratorCancellation] CancellationToken ct) { await Task.Yield(); yield return "1"; yield return "2"; yield return "3"; }
    public void Ping(string value) => api.Pong(value);
    public void Pong(string value) => PongResult.TrySetResult(value);
}
