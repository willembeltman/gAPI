using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace gAPI.Core.Helpers;

[JsonConverter(typeof(PooledBufferJsonConverter))]
public sealed class PooledBuffer : IDisposable
{
    public static readonly PooledBuffer Empty = new([], 0, isPooled: false);

    private byte[]? _buffer;
    private readonly int _length;
    private readonly bool _isPooled;

    private PooledBuffer(byte[] buffer, int length, bool isPooled)
    {
        _buffer = buffer;
        _length = length;
        _isPooled = isPooled;
    }

    public static PooledBuffer Rent(int length)
    {
        if (length < 0)
            throw new ArgumentOutOfRangeException(nameof(length));

        if (length == 0)
            return Empty;

        var buffer = ArrayPool<byte>.Shared.Rent(length);
        return new PooledBuffer(buffer, length, isPooled: true);
    }

    public static PooledBuffer CopyFrom(ReadOnlySpan<byte> source)
    {
        if (source.IsEmpty)
            return Empty;

        var pooled = Rent(source.Length);
        source.CopyTo(pooled.Span);
        return pooled;
    }

    public static PooledBuffer Wrap(byte[] buffer, int length)
    {
        if (length == 0)
            return Empty;

        return new PooledBuffer(buffer, length, isPooled: false);
    }

    public static PooledBuffer Wrap(byte[] buffer)
        => Wrap(buffer, buffer.Length);

    public int Length => _length;

    public bool IsEmpty => _length == 0;

    public byte[] Buffer => _buffer ?? throw new ObjectDisposedException(nameof(PooledBuffer));

    public Span<byte> Span => (_buffer ?? throw new ObjectDisposedException(nameof(PooledBuffer))).AsSpan(0, _length);

    public ReadOnlySpan<byte> ReadOnlySpan => (_buffer ?? throw new ObjectDisposedException(nameof(PooledBuffer))).AsSpan(0, _length);

    public Memory<byte> Memory => (_buffer ?? throw new ObjectDisposedException(nameof(PooledBuffer))).AsMemory(0, _length);

    public ReadOnlyMemory<byte> ReadOnlyMemory => (_buffer ?? throw new ObjectDisposedException(nameof(PooledBuffer))).AsMemory(0, _length);

    public ArraySegment<byte> Segment => new(_buffer ?? throw new ObjectDisposedException(nameof(PooledBuffer)), 0, _length);

    public void Dispose()
    {
        if (!_isPooled)
            return;

        var buffer = Interlocked.Exchange(ref _buffer, null);
        if (buffer != null)
            ArrayPool<byte>.Shared.Return(buffer);
    }
}

public sealed class PooledBufferJsonConverter : JsonConverter<PooledBuffer>
{
    public override PooledBuffer Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return PooledBuffer.Empty;

        var bytes = reader.GetBytesFromBase64();
        return PooledBuffer.Wrap(bytes);
    }

    public override void Write(Utf8JsonWriter writer, PooledBuffer value, JsonSerializerOptions options)
    {
        if (value == null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteBase64StringValue(value.ReadOnlySpan);
    }
}
