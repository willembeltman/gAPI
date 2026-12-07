using gAPI.Core.Ids;
using gAPI.Fabric.Server.Helpers;
using gAPI.Fabric.Server.Interfaces;
using gAPI.Fabric.Server.Services;

namespace gAPI.Fabric.Server.Models;

public class BusServiceSubscription : PerformanceCounter, IActor
{
    public BusServiceSubscription(ServiceSubscriptionId serviceSubscriptionId, FabricBusHost connection)
    {
        ServiceSubscriptionId = serviceSubscriptionId;
        Connection = connection;
    }

    public ServiceSubscriptionId ServiceSubscriptionId { get; }
    public FabricBusHost Connection { get; }
}
