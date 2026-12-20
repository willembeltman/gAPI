using gAPI.Core.Attributes;

namespace gAPI.Test.WssEndpoints.LanContracts;

[GenerateApi]
public interface ILanProbe
{
    Task<string> Identify(CancellationToken ct);
    void Probe(string value, CancellationToken ct);
}
