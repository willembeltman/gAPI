using System.Runtime.CompilerServices;
using gAPI.Core.Dtos;
using gAPI.Core.Helpers;
using gAPI.Core.Ids;
using gAPI.Core.Server.Collections;
using gAPI.Core.Server.Fabric;
using gAPI.Core.Server.Interfaces;

namespace gAPI.Core.Server.Sse;

public sealed class ApiInputStreamCall : IDisposable
{
    private readonly StreamingCache cache;
    private readonly FabricClient fabric;
    private readonly IServiceSubscription subscription;
    private readonly RoutingDto routing;
    private readonly CancellationTokenSourceDispose timeout;

    private ApiInputStreamCall(StreamingCache cache, FabricClient fabric, IServiceSubscription subscription,
        RequestId request, string method, CancellationToken ct)
    {
        (this.cache, this.fabric, this.subscription) = (cache, fabric, subscription);
        timeout = new(TimeSpan.FromMinutes(2), ct);
        routing = new(fabric.FabricManagerId, fabric.FabricConnectionId, request, subscription.ServiceId,
            new(method), false, false, timeout.TimeoutDuration, null, null);
    }

    public static ApiInputStreamCall? Open(IServerAuthenticationService auth, ServiceSubscriptionCollection subscriptions,
        StreamingCache cache, FabricClient fabric, string subscriptionId, string requestId, string method, CancellationToken ct)
    {
        if (!auth.Initialized || auth.Result.Forbidden || subscriptionId.Length != 32 || requestId.Length != 43 ||
            !subscriptions.TryGetServiceSubscription(new(subscriptionId), out var subscription) ||
            subscription is not SseServiceSubscription || subscription.ServiceId.Value != "gapi-api-stream" ||
            subscription.SessionId != auth.SessionId || subscription.UserId != auth.UserId)
            return null;

        var request = new RequestId(requestId);
        if (!cache.TryRegisterApiInputOwner(request, auth.SessionId, auth.UserId))
            return null;
        return new(cache, fabric, subscription, request, method, ct);
    }

    public async IAsyncEnumerable<T> Read<T>(int index, [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, ct);
        await foreach (var bytes in fabric.RegisterRemoteAsyncEnumerableArgumentByte_ToClient(subscription, routing, index, timeout)
            .WithCancellation(linked.Token))
        {
            using (bytes)
                yield return ApiEnumerablePayload.Deserialize<T>(bytes);
        }
    }

    public IAsyncEnumerable<byte[]> ReadBinary(int index, bool segmented, int maxBytes, CancellationToken ct) =>
        segmented
            ? BinaryPayloadChunks.JoinItems(Read<ReadOnlyMemory<byte>>(index, ct),
                BinaryPayloadChunks.DefaultSsePackageBudget, maxBytes, ct)
            : Read<byte[]>(index, ct);

    public async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadBinaryMemory(int index, bool segmented, int maxBytes,
        [EnumeratorCancellation] CancellationToken ct)
    {
        if (segmented)
        {
            await foreach (var item in ReadBinary(index, true, maxBytes, ct).WithCancellation(ct))
                yield return item;
        }
        else
        {
            await foreach (var item in Read<ReadOnlyMemory<byte>>(index, ct).WithCancellation(ct))
                yield return item;
        }
    }

    public void Dispose()
    {
        timeout.Cancel();
        timeout.Dispose();
        cache.RemoveApiInputOwner(routing.RequestId);
    }
}
