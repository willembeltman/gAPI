using gAPI.Core.Helpers;
using gAPI.Core.Ids;
using gAPI.Core.Server.Config;
using gAPI.Core.Server.Dtos;

namespace gAPI.Core.Server.Interfaces;

public interface IBaseBusConnection
{
    BusConnectionId BusConnectionId { get; }
    ServiceBusConfig Config { get; }

    Task WaitForConnectionAsync(CancellationToken ct);

    void RegisterTimeout(BusRoutingDto routing, CancellationTokenSourceDispose cts);
    void UnRegisterTimeout(BusRoutingDto routing, CancellationTokenSourceDispose cts);

    void RegisterAsyncEnumerableArgument<T>(BusRoutingDto routing, int argumentIndex, IAsyncEnumerable<T> source, Func<T, PooledBuffer> serializer, CancellationTokenSourceDispose cts);
    Task UnRegisterAsyncEnumerableArgument(BusRoutingDto routing, int argumentIndex);

    Task SendFireAndForgetAsync(BusRoutingDto routing, PooledBuffer data, CancellationToken ct);
    Task SendAsync(BusRoutingDto routing, PooledBuffer data, CancellationTokenSourceDispose cts);
    IAsyncEnumerable<PooledBuffer> InvokeAsync(BusRoutingDto routing, PooledBuffer data, CancellationTokenSourceDispose cts, CancellationToken ct);
}
