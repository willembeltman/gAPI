using gAPI.Core.Attributes;

namespace gAPI.Example.Shared.ApiPublic;

[GenerateHub]
public interface IApiHub
{
    void SendAndForget(string message, CancellationToken ct);
    Task Send(string message, CancellationToken ct);
    IAsyncEnumerable<string> InvokeList(string name, CancellationToken ct);
    void Ping(string v);
    void Pong(string v);
}
