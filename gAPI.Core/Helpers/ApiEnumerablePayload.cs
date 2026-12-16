using System.Text.Json;

namespace gAPI.Core.Helpers;

// The existing SSE streaming messages already carry a PooledBuffer.
public static class ApiEnumerablePayload
{
    public static PooledBuffer Serialize<T>(T value) => value switch
    {
        byte[] array => PooledBuffer.CopyFrom(array),
        ReadOnlyMemory<byte> bytes => PooledBuffer.CopyFrom(bytes.Span),
        Memory<byte> bytes => PooledBuffer.CopyFrom(bytes.Span),
        PooledBuffer pooled => PooledBuffer.CopyFrom(pooled.ReadOnlySpan),
        _ => PooledBuffer.Wrap(JsonSerializer.SerializeToUtf8Bytes(value))
    };

    public static T Deserialize<T>(PooledBuffer bytes)
    {
        if (typeof(T) == typeof(byte[])) return (T)(object)bytes.ReadOnlySpan.ToArray();
        if (typeof(T) == typeof(ReadOnlyMemory<byte>)) return (T)(object)(ReadOnlyMemory<byte>)bytes.ReadOnlySpan.ToArray();
        if (typeof(T) == typeof(Memory<byte>)) return (T)(object)bytes.ReadOnlySpan.ToArray().AsMemory();
        if (typeof(T) == typeof(PooledBuffer)) return (T)(object)PooledBuffer.CopyFrom(bytes.ReadOnlySpan);
        return JsonSerializer.Deserialize<T>(bytes.ReadOnlySpan)!;
    }
}
