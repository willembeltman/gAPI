using gAPI.Core.Ids;
using gAPI.Fabric.Server.Helpers;
using gAPI.Fabric.Server.Interfaces;
using gAPI.Fabric.Server.Services;

namespace gAPI.Fabric.Server.Models;

public class BusServiceSubscription : PerformanceCounter, IActor
{
    public BusServiceSubscription(ServiceSubscriptionId serviceSubscriptionId, BusConnectionId busConnectionId, FabricBusHost connection)
    {
        ServiceSubscriptionId = serviceSubscriptionId;
        BusConnectionId = busConnectionId;
        Connection = connection;
    }

    public ServiceSubscriptionId ServiceSubscriptionId { get; }
    public BusConnectionId BusConnectionId { get; }
    public FabricBusHost Connection { get; }
}
