using gAPI.Core.Attributes;

namespace gAPI.Test.WssEndpoints.HomeContracts;

[GenerateApi]
public interface IHomeProbe
{
    void SendShared(SharedPayload payload, CancellationToken ct);
    Task<string> IdentifyShared(SharedPayload payload, CancellationToken ct);
    Task<string> Identify(CancellationToken ct);
    void Probe(string value, CancellationToken ct);
}

public sealed record SharedPayload(SharedDetail Detail);
public sealed record SharedDetail(string Value);
