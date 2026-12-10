using gAPI.Core.Attributes;
using gAPI.Core.Helpers;

namespace gAPI.Core.Server.Dtos;

[GenerateSerializer]
public record BusSendRequestDto(
    BusRoutingDto Routing,
    PooledBuffer BinaryData) : IDisposable
{
    public void Dispose() => BinaryData.Dispose();
}