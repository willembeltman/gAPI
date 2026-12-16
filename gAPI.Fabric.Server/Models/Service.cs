using gAPI.Core.Ids;
using gAPI.Fabric.Server.Helpers;
using gAPI.Fabric.Server.Interfaces;
using gAPI.Fabric.Server.Services;
using System.Collections.Concurrent;

namespace gAPI.Fabric.Server.Models;

public class Service(ServiceId Id, FabricManager FabricManager) : PerformanceCounter, IActor
{
    private readonly object busSubscriptionsLock = new();
    public ServiceId Id { get; } = Id;
    public FabricManager FabricManager { get; } = FabricManager;
    public ConcurrentDictionary<UserId, UserSubsciption> Users { get; } = new();
    public ConcurrentDictionary<SessionId, SessionSubscription> Sessions { get; } = new();
    public ConcurrentDictionary<FabricConnectionId, FabricHost> Connections { get; } = new();
    public ConcurrentDictionary<BusConnectionId, BusConnection> BusConnections { get; } = new();
    public ConcurrentDictionary<ServiceSubscriptionId, BusServiceSubscription> BusServiceSubscriptions { get; } = new();

    public async Task Subscribe(FabricHost connection, UserId? userId, SessionId sessionId, long receiveSize)
    {
        if (userId != null)
        {
            Users.AddOrUpdate(userId,
                (userId) =>
                {
                    var user = new UserSubsciption(userId);
                    user.Subscribe(connection);
                    return user;
                },
                (userId, user) =>
                {
                    user.Subscribe(connection);
                    return user;
                });
        }
        Sessions.AddOrUpdate(sessionId,
            (sessionId) =>
            {
                var session = new SessionSubscription(sessionId);
                session.Subscribe(connection);
                return session;
            },
            (sessionId, session) =>
            {
                session.Subscribe(connection);
                return session;
            });
        Connections.TryAdd(connection.FabricConnectionId, connection);
        EnqueueReceive(receiveSize);
    }
    public async Task Unsubscribe(FabricHost connection, UserId? userId, SessionId sessionId, long receiveSize)
    {
        if (userId != null)
            Users.TryRemove(userId, out _);
        Sessions.TryRemove(sessionId, out _);
        Connections.TryRemove(connection.FabricConnectionId, out _);
        EnqueueReceive(receiveSize);
    }
    public Task BusSubscribe(FabricBusHost connection, BusConnectionId busConnectionId, ServiceSubscriptionId serviceSubscriptionId, long receiveSize)
    {
        lock (busSubscriptionsLock)
        {
            BusConnections.AddOrUpdate(busConnectionId,
                id => new BusConnection(id, connection),
                (id, current) => current.Connection == connection ? current : new BusConnection(id, connection));
            BusServiceSubscriptions.AddOrUpdate(serviceSubscriptionId,
                id => new BusServiceSubscription(id, busConnectionId, connection),
                (id, current) => current.Connection == connection && current.BusConnectionId == busConnectionId
                    ? current
                    : new BusServiceSubscription(id, busConnectionId, connection));
        }
        EnqueueReceive(receiveSize);
        return Task.CompletedTask;
    }

    public Task BusUnsubscribe(FabricBusHost connection, BusConnectionId busConnectionId, ServiceSubscriptionId serviceSubscriptionId, long receiveSize)
    {
        lock (busSubscriptionsLock)
        {
            if (BusServiceSubscriptions.TryGetValue(serviceSubscriptionId, out var subscription) &&
                subscription.Connection == connection && subscription.BusConnectionId == busConnectionId)
            {
                BusServiceSubscriptions.TryRemove(serviceSubscriptionId, out _);
                // Multiple instances of a service (e.g. active cameras) share one bus connection.
                if (BusConnections.TryGetValue(busConnectionId, out var route) && route.Connection == connection &&
                    !BusServiceSubscriptions.Values.Any(s => s.Connection == connection && s.BusConnectionId == busConnectionId))
                {
                    BusConnections.TryRemove(busConnectionId, out _);
                }
            }
        }
        EnqueueReceive(receiveSize);
        return Task.CompletedTask;
    }
    internal void RemoveConnection(FabricHost host)
    {
        foreach (var user in Users.Values)
        {
            user.RemoveHost(host);
        }
        foreach (var session in Sessions.Values)
        {
            session.RemoveHost(host);
        }
        Connections.TryRemove(host.FabricConnectionId, out _);
    }

    internal void RemoveBusConnection(FabricBusHost host)
    {
        lock (busSubscriptionsLock)
        {
            foreach (var subscription in BusServiceSubscriptions.Values)
            {
                if (subscription.Connection == host)
                    BusServiceSubscriptions.TryRemove(subscription.ServiceSubscriptionId, out _);
            }

            foreach (var route in BusConnections.Values)
            {
                if (route.Connection == host)
                    BusConnections.TryRemove(route.BusConnectionId, out _);
            }
        }
    }
    public (IEnumerable<FabricHost>, IActor) GetFabricHosts(UserId? userId, SessionId? sessionId)
    {
        if (userId != null)
        {

            if (Users.TryGetValue(userId, out var user) == false)
                return ([], this);
            return (user.Connections.Values, user);
        }
        else if (sessionId != null)
        {
            if (Sessions.TryGetValue(sessionId, out var session) == false)
                return ([], this);
            return (session.Connections.Values, session);
        }
        else
        {
            return (Connections.Values, this);
        }
    }

    public override string ToString()
    {
        return Id.ToString();
    }
}