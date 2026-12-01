namespace gAPI.Core.Dtos;

public record StreamingHandler(
    bool IsCompleted,
    bool IsCancelled,
    ExceptionDto? Exception,
    byte[] BinaryData);
