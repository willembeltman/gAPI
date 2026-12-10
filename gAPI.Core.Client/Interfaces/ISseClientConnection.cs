using gAPI.Core.Dtos;
using gAPI.Core.Helpers;
using gAPI.Core.Ids;

namespace gAPI.Core.Client.Interfaces;

public interface ISseClientConnection : IDisposable
{
    bool Initialized { get; }

    void Start(CancellationToken ct);

    Task<List<ServiceSubscriptionKeyDto>> SubscribeAsync(object implementation, CancellationToken ct = default);
    Task<List<ServiceSubscriptionKeyDto>> UnsubscribeAsync(object implementation, CancellationToken ct = default);

    Task Send_SendRequest_ToServiceAsync(
        ServiceId serviceId,
        ServiceMethodId methodId,
        PooledBuffer data,
        CancellationToken ct);
    IAsyncEnumerable<PooledBuffer> Send_InvokeRequest_ToServiceAsync(
        ServiceId serviceId,
        ServiceMethodId methodId,
        PooledBuffer data,
        CancellationToken ct);

}
