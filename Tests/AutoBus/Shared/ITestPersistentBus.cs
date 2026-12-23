using gAPI.Core.Attributes;

namespace gAPI.Test.AutoBus.Shared;

[GenerateBus]
public interface ITestPersistentBus
{
    [IsPersistent]
    Task Deliver(string value, CancellationToken ct);
}

[GenerateBus]
public interface ITestPersistentMetadata
{
    Task<string> GetDelivered(CancellationToken ct);
    Task<int> GetAttempts(CancellationToken ct);
}
