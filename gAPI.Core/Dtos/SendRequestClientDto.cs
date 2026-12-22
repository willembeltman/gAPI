using gAPI.Core.Attributes;
using gAPI.Core.Helpers;

namespace gAPI.Core.Dtos;

[GenerateSerializer]
public record SendRequestClientDto(
    RoutingDto Routing,
    PooledBuffer BinaryData,
    bool StateIsChanged,
    string? StateData,
    string? ClientPath = null)
    : SendRequestDto(Routing, BinaryData);
