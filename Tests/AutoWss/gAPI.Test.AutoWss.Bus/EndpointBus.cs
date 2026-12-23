using gAPI.Core.Ids;
using gAPI.Core.Server.Interfaces;
using gAPI.Test.AutoWss.Shared;
using System.Runtime.CompilerServices;

namespace gAPI.Test.AutoWss.Bus;

public sealed class EndpointBus : IEndpointBus, IHostedBusService
{
    private string lastMessage = string.Empty;
    public Task OnStartedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnStoppedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnSubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct) { Console.WriteLine("BUS READY"); return Task.CompletedTask; }
    public Task OnUnsubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct) => Task.CompletedTask;
    public Task<int> GetProcessId(CancellationToken ct) => Task.FromResult(Environment.ProcessId);
    public void SendAndForget(string message, CancellationToken ct) => lastMessage = message;
    public Task Send(string message, CancellationToken ct) { lastMessage = message; return Task.CompletedTask; }
    public async Task SendWithList(IAsyncEnumerable<string> list, CancellationToken ct) => lastMessage = await InvokeTaskWithList(list, ct);
    public Task<string> GetLastMessage(CancellationToken ct) => Task.FromResult(lastMessage);
    public Task<string> InvokeTask(string name, CancellationToken ct) => Task.FromResult(name);
    public async Task<string> InvokeTaskWithList(IAsyncEnumerable<string> list, CancellationToken ct)
    {
        var values = new List<string>();
        await foreach (var item in list.WithCancellation(ct)) values.Add(item);
        return string.Join(",", values);
    }
    public async IAsyncEnumerable<string> InvokeList(string name, [EnumeratorCancellation] CancellationToken ct) { yield return "1"; await Task.Yield(); yield return "2"; yield return "3"; }
    public IAsyncEnumerable<string> InvokeListWithList(IAsyncEnumerable<string> list, CancellationToken ct) => list;
}
