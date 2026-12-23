using gAPI.Core.Attributes;

namespace gAPI.Test.AutoApiEndpoints.Shared;

[GenerateBus]
public interface IApiEndpointBus
{
    Task<int> GetProcessId(CancellationToken ct);
    Task<Stream> OpenBinaryStream(bool holdOpen, CancellationToken ct);
    Task<Stream> EchoBinaryStream(Stream input, CancellationToken ct);
}
