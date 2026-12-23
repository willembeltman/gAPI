using gAPI.Core.Attributes;

namespace gAPI.Test.AutoWss.Shared;

[GenerateBus]
public interface IEndpointBus
{
    Task<int> GetProcessId(CancellationToken ct);
    void SendAndForget(string message, CancellationToken ct);
    Task Send(string message, CancellationToken ct);
    Task SendWithList(IAsyncEnumerable<string> list, CancellationToken ct);
    Task<string> InvokeTask(string name, CancellationToken ct);
    Task<string> InvokeTaskWithList(IAsyncEnumerable<string> list, CancellationToken ct);
    IAsyncEnumerable<string> InvokeList(string name, CancellationToken ct);
    IAsyncEnumerable<string> InvokeListWithList(IAsyncEnumerable<string> list, CancellationToken ct);
    Task<string> GetLastMessage(CancellationToken ct);
}
