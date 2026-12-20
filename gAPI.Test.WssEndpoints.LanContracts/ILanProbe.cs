using gAPI.Core.Attributes;
using gAPI.Test.WssEndpoints.HomeContracts;

namespace gAPI.Test.WssEndpoints.LanContracts;

[GenerateApi]
public interface ILanProbe
{
    void SendShared(SharedPayload payload, CancellationToken ct);
    Task<string> IdentifyShared(SharedPayload payload, CancellationToken ct);
    Task<string> Identify(CancellationToken ct);
    void Probe(string value, CancellationToken ct);
}
