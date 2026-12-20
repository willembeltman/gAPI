using gAPI.Core.Attributes;

namespace gAPI.Test.WssEndpoints.HomeContracts;

[GenerateApi]
public interface IHomeProbe
{
    Task<string> Identify(CancellationToken ct);
    void Probe(string value, CancellationToken ct);
}
