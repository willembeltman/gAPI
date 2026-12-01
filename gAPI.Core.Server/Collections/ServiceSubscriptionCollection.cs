using gAPI.Core.Dtos;
using gAPI.Core.Ids;
using gAPI.Core.Server.Interfaces;
using System.Collections.Concurrent;

namespace gAPI.Core.Server.Collections;

public sealed class ServiceSubscriptionCollection
{
    readonly ConcurrentDictionary<ServiceSubscriptionId, IServiceSubscription> ServiceSubscriptions = new();
    readonly ConcurrentDictionary<ServiceId, ConcurrentDictionary<ServiceSubscriptionId, IServiceSubscription>> Services = [];

    public IEnumerable<IServiceSubscription> All => ServiceSubscriptions.Values;

    public void Add(IServiceSubscription client)
    {
        ServiceSubscriptions[client.Id] = client;
        var connections = Services.GetOrAdd(client.ServiceId, (_) => { return new ConcurrentDictionary<ServiceSubscriptionId, IServiceSubscription>(); });
        connections[client.Id] = client;
    }

    public bool Remove(IServiceSubscription client)
    {
        var res = ServiceSubscriptions.TryRemove(client.Id, out _);
        var connections = Services.GetOrAdd(client.ServiceId, (_) => { return new ConcurrentDictionary<ServiceSubscriptionId, IServiceSubscription>(); });
        if (connections.TryRemove(client.Id, out _) == false)
        {
            res = false;
        }
        return res;
    }

    public bool TryGetServiceSubscription(ServiceSubscriptionId serviceSubscriptionId, out IServiceSubscription serviceSubscription)
    {
        serviceSubscription = default!;
        if (ServiceSubscriptions.TryGetValue(serviceSubscriptionId, out var foundServiceSubscription))
        {
            serviceSubscription = foundServiceSubscription;
            return true;
        }
        return false;
    }

    public bool TryGetService(ServiceId serviceId, out ConcurrentDictionary<ServiceSubscriptionId, IServiceSubscription> service)
    {
        service = default!;
        if (Services.TryGetValue(serviceId, out var foundService))
        {
            service = foundService;
            return true;
        }
        return false;
    }

    public IEnumerable<IServiceSubscription> GetServiceSubscriptions(RoutingDto routing)
    {
        if (TryGetService(routing.ServiceId, out var serviceSubscriptions) == false)
            return [];

        return serviceSubscriptions.Values
            .Where(SseServiceSubscription =>
                // Mogelijkheid 1: Naar iedereen: Beide null
                (routing.SessionId == null && routing.UserId == null) ||
                // Mogelijkheid 2: Naar session: Session not null
                (routing.SessionId != null && SseServiceSubscription.SessionId == routing.SessionId) ||
                // Mogelijkheid 3: Naar user: User not null
                (routing.UserId != null && SseServiceSubscription.UserId == routing.UserId))
            .GroupBy(a => a.ClientConnectionId)
            .Select(a => a.First());
    }
}