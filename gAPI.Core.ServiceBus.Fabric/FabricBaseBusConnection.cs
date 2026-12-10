using gAPI.Core.Dtos;
using gAPI.Core.Helpers;
using gAPI.Core.Ids;
using gAPI.Core.Server.Config;
using gAPI.Core.Server.Dtos;
using gAPI.Core.Server.Fabric;
using gAPI.Core.Server.Interfaces;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Collections.Generic;

namespace gAPI.Core.ServiceBus.Fabric;

public abstract class FabricBaseBusConnection(
#pragma warning disable CS9113 // Parameter is unread.
    IHostApplicationLifetime appLifetime,
    ILoggerFactory loggerFactory,
#pragma warning restore CS9113 // Parameter is unread.
    BusFabricClient fabricClient,
    ServiceBusConfig config)
    : IFabricBaseBusConnection
{
    private readonly ILogger Logger = loggerFactory.CreateLogger<FabricBaseBusConnection>();

    public BusConnectionId BusConnectionId { get; private set; } = BusConnectionId.New();
    public ServiceBusConfig Config { get; } = config;
    protected virtual IEnumerable<KeyValuePair<object, ServiceSubscriptionKeyDto>> ServiceSubscriptions => [];
    protected virtual bool IsCurrentSubscription(object implementation, ServiceSubscriptionKeyDto subscription) => true;

    public void Start(CancellationToken ct)
    {
        fabricClient.Start(this, ct);
    }
    public Task WaitForConnectionAsync(CancellationToken ct)
    {
        return fabricClient.WaitForConnectionAsync(ct);
    }

    // This is called AFTER the service has been registered for service routing
    // (with the Send_SendRequest_ToServiceAsync / Send_InvokeRequest_ToServiceAsync calls)
    protected Task<ServiceSubscriptionId> SendSubscribeAsync(object implementation, ServiceId serviceId, ServiceSubscriptionId serviceSubscriptionId, CancellationToken ct)
        => fabricClient.BusSubscribeAsync(this, implementation, serviceId, serviceSubscriptionId, ct);
    // This is called AFTER the service has been unregistered for service routing
    // (with the Send_SendRequest_ToServiceAsync / Send_InvokeRequest_ToServiceAsync calls)
    protected Task SendUnsubscribeAsync(object implementation, ServiceId serviceId, ServiceSubscriptionId serviceSubscriptionId, CancellationToken ct)
        => fabricClient.BusUnsubscribeAsync(this, implementation, serviceId, serviceSubscriptionId, ct);

    // This is called when a service has to be called through the service bus
    public Task SendFireAndForgetAsync(BusRoutingDto routing, PooledBuffer data, CancellationToken ct)
        => fabricClient.SendFireAndForgetAsync(this, new(routing, data), ct);
    public Task SendAsync(BusRoutingDto routing, PooledBuffer data, CancellationTokenSourceDispose cts)
        => fabricClient.SendAsync(this, new(routing, data), cts);
    public IAsyncEnumerable<PooledBuffer> InvokeAsync(BusRoutingDto routing, PooledBuffer data, CancellationTokenSourceDispose cts, CancellationToken ct)
        => fabricClient.InvokeAsync(this, new(routing, data), cts, ct);

    // Therse functions are called when there are Enumerable arguments 
    public void RegisterTimeout(BusRoutingDto routing, CancellationTokenSourceDispose cts)
        => fabricClient.RegisterTimeout(routing, cts);
    public void UnRegisterTimeout(BusRoutingDto routing, CancellationTokenSourceDispose cts)
        => fabricClient.UnRegisterTimeout(routing, cts);

    protected IAsyncEnumerable<T> RegisterRemoteAsyncEnumerableArgument<T>(BusRoutingDto routing, int argumentIndex, Func<PooledBuffer, T> deserializer, CancellationTokenSourceDispose timeoutCts) 
        => fabricClient.RegisterBusRemoteAsyncEnumerableArgument<T>(routing, argumentIndex, deserializer, timeoutCts);
    public void RegisterAsyncEnumerableArgument<T>(BusRoutingDto routing, int argumentIndex, IAsyncEnumerable<T> source, Func<T, PooledBuffer> serializer, CancellationTokenSourceDispose timeoutCts)
        => fabricClient.RegisterBusAsyncEnumerableArgument<T>(routing, argumentIndex, source, serializer, timeoutCts);
    public async Task UnRegisterAsyncEnumerableArgument(BusRoutingDto routing, int argumentIndex) 
        => await fabricClient.UnRegisterBusAsyncEnumerableArgument(routing, argumentIndex);

    // Callbacks from fabric (to the actual services)
    public virtual async Task OnDisconnectedAsync(CancellationToken lifeCycleCt)
    {
        foreach (var (implementation, subscription) in ServiceSubscriptions)
        {
            if (!IsCurrentSubscription(implementation, subscription))
                continue;

            if (implementation is not IBusServiceSubscription serviceSubscription)
                continue;

            try
            {
                await serviceSubscription.OnUnsubscribedAsync(
                    subscription.ServiceId,
                    subscription.ServiceSubscriptionId,
                    lifeCycleCt);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Bus service unsubscribe callback failed for {ServiceId}", subscription.ServiceId);
            }
        }
    }

    public virtual async Task OnRestoreSubscriptionsAsync(CancellationToken lifeCycleCt)
    {
        foreach (var (implementation, subscription) in ServiceSubscriptions)
        {
            if (!IsCurrentSubscription(implementation, subscription))
                continue;

            await SendSubscribeAsync(
                implementation,
                subscription.ServiceId,
                subscription.ServiceSubscriptionId,
                lifeCycleCt);
        }
    }

    // Calling this will route the request to service
    public abstract Task Send_FireAndForgetRequest_ToServiceAsync(BusSendRequestDto requestDto, CancellationToken ct);
    public abstract Task Send_SendRequest_ToServiceAsync(BusSendRequestDto sendRequest, CancellationTokenSourceDispose timeoutCts);
    public abstract IAsyncEnumerable<PooledBuffer> Send_InvokeRequest_ToServiceAsync(BusInvokeRequestDto invokeRequest, CancellationTokenSourceDispose timeoutCts, CancellationToken ct);

}
