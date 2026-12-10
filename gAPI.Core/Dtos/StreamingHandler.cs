using gAPI.Core.Helpers;

namespace gAPI.Core.Dtos;

public record StreamingHandler(
    bool IsCompleted,
    bool IsCancelled,
    ExceptionDto? Exception,
    PooledBuffer BinaryData) : IDisposable
{
    public void Dispose() => BinaryData.Dispose();
}
