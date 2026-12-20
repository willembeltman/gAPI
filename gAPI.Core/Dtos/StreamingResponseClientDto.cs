using gAPI.Core.Attributes;
using gAPI.Core.Helpers;
using gAPI.Core.Ids;

namespace gAPI.Core.Dtos;

[GenerateSerializer]
public record StreamingResponseClientDto(
    RoutingDto Routing,
    int ArgumentIndex,
    StreamId StreamId,
    bool IsCompleted,
    bool IsCancelled,
    ExceptionDto? Exception,
    PooledBuffer BinaryData,
    bool StateIsChanged,
    string? StateData)
    : StreamingResponseDto(Routing, ArgumentIndex, StreamId, IsCompleted, IsCancelled, Exception, BinaryData);
