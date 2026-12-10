using gAPI.Core.Attributes;
using gAPI.Core.Helpers;
using gAPI.Core.Ids;

namespace gAPI.Core.Dtos;

[GenerateSerializer]
public record StreamingResponseDto(
    RoutingDto Routing,
    int ArgumentIndex,
    StreamId StreamId,
    bool IsCompleted,
    bool IsCancelled,
    ExceptionDto? Exception,
    PooledBuffer BinaryData) : IDisposable
{
    public void Dispose() => BinaryData.Dispose();
}
