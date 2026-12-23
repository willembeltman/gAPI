using gAPI.Core.Attributes;
namespace gAPI.Test.AutoBus.Shared;
[GenerateBus]
public interface ITestClientBus
{
    Task<string> Ping(string value, CancellationToken ct);
}
