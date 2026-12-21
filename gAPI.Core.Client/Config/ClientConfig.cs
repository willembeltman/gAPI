using Microsoft.Extensions.Logging;

namespace gAPI.Core.Client.Config;

public record ClientConfig(
    string ApiBackendUrl,
    string? WssBackendUrl,
    int? MaxPackageSize = null,
    LogLevel MinimumLogLevel = LogLevel.Warning,
    TimeSpan? KeepAliveInterval = null,
    TimeSpan? KeepAliveTimeout = null)
{
    public int BinaryStreamChunkBytes { get; init; } = gAPI.Core.Helpers.BinaryPayloadChunks.DefaultStreamChunkBytes;

    public int MaxBinaryItemBytes { get; init; } = gAPI.Core.Helpers.BinaryPayloadChunks.DefaultMaxItemBytes;
}