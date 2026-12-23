namespace gAPI.Core.Server.Backplane;

/// <summary>Transient, cluster-scoped realtime transport. Null target broadcasts to all members.</summary>
public interface IBackplaneTransport : IAsyncDisposable
{
    Task ConnectAsync(string memberId, Func<string, byte[], CancellationToken, Task> receive, CancellationToken ct);
    Task PublishAsync(string? targetMemberId, byte[] payload, CancellationToken ct);
    Task WaitForDisconnectAsync(CancellationToken ct);
}

public interface IBackplaneTransportFactory
{
    IBackplaneTransport Create();
}
