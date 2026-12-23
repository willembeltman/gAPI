using gAPI.Core.Attributes;
using gAPI.Core.Ids;
namespace gAPI.Test.AutoBus.Shared;
[GenerateBus]
public interface ITestBusMetadata
{
    Task<string> GetReceived(CancellationToken ct);
    Task<ServiceSubscriptionId> GetSubscription(CancellationToken ct);
    Task<BusConnectionId> GetConnection(CancellationToken ct);
}
