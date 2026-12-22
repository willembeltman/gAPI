using gAPI.Core.Attributes;
using gAPI.Core.Helpers;

namespace gAPI.Core.Dtos;

[GenerateSerializer]
public record InvokeRequestClientDto(
    RoutingDto Routing,
    PooledBuffer BinaryData,
    bool StateIsChanged,
    string? StateData,
    string? ClientPath = null)
    : InvokeRequestDto(Routing, BinaryData);
