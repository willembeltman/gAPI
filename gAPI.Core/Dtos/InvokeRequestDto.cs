using gAPI.Core.Attributes;
using gAPI.Core.Helpers;

namespace gAPI.Core.Dtos;

[GenerateSerializer]
public record InvokeRequestDto(
    RoutingDto Routing,
    PooledBuffer BinaryData) : IDisposable
{
    public void Dispose() => BinaryData.Dispose();
}
