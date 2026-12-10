using gAPI.Core.Attributes;
using gAPI.Core.AttributesSerializers;
using gAPI.Core.Helpers;

namespace gAPI.Core.Serializers;

public static class PooledBufferSerializer
{
    private const int MaxByteArrayLength = 1024 * 1024 * 1024; // 1 GB

    [IsSerializerRead]
    public static PooledBuffer ReadPooledBuffer(this BinaryReader br, int maxBufferSize)
    {
        var len = br.ReadInt32();
        if (len < 0 || len > MaxByteArrayLength || len > maxBufferSize)
            throw new Exception("Array too big or invalid length");

        if (len == 0)
            return PooledBuffer.Empty;

        var pooled = PooledBuffer.Rent(len);
        try
        {
            var span = pooled.Span;
            var totalRead = 0;
            while (totalRead < len)
            {
                var read = br.Read(span.Slice(totalRead));
                if (read == 0)
                    throw new EndOfStreamException("Unexpected end of stream while reading PooledBuffer");
                totalRead += read;
            }

            return pooled;
        }
        catch
        {
            pooled.Dispose();
            throw;
        }
    }

    [IsSerializerWrite]
    public static void Write(this BinaryWriter bw, PooledBuffer value)
    {
        if (value.Length > MaxByteArrayLength)
            throw new Exception("Array too big to send");

        bw.Write(value.Length);
        if (value.Length > 0)
            bw.Write(value.ReadOnlySpan);
    }

    [IsSpanSerializerRead]
    public static PooledBuffer ReadPooledBuffer(this ReadOnlySpan<byte> span, ref int offset, int maxBufferSize)
    {
        var byteCount = PrimitivesSpanSerializer.ReadInt32(span, ref offset);
        if (byteCount < 0 || byteCount > MaxByteArrayLength || byteCount > maxBufferSize)
            throw new Exception("Array too big or invalid length");

        if (byteCount == 0)
            return PooledBuffer.Empty;

        var res = PooledBuffer.Rent(byteCount);
        span.Slice(offset, byteCount).CopyTo(res.Span);
        offset += byteCount;
        return res;
    }

    [IsSpanSerializerWrite]
    public static void Write(this ref Span<byte> span, ref int offset, PooledBuffer value)
    {
        var byteCount = value.Length;
        if (byteCount > MaxByteArrayLength)
            throw new Exception("Array too big to send");

        PrimitivesSpanSerializer.WriteInt32(ref span, ref offset, byteCount);
        if (byteCount > 0)
            value.ReadOnlySpan.CopyTo(span.Slice(offset, byteCount));
        offset += byteCount;
    }

    [IsSpanSerializerLength]
    public static int Length(ref int offset, PooledBuffer value)
    {
        offset += 4 + value.Length;
        return offset;
    }

    [IsMultipartFormDataContentSerializer]
    public static void Write(this MultipartFormDataContent content, string name, PooledBuffer value)
    {
        if (value == null)
            return;

        if (value.Length > MaxByteArrayLength)
            throw new Exception("Array too big to send");

        content.Add(new ByteArrayContent(value.Buffer, 0, value.Length), name, "file");
    }

    [IsComparer]
    public static bool IsDifferent(this PooledBuffer value, PooledBuffer otherValue)
    {
        if (ReferenceEquals(value, otherValue))
            return false;

        if (value == null || otherValue == null)
            return true;

        return !value.ReadOnlySpan.SequenceEqual(otherValue.ReadOnlySpan);
    }

    [IsCreateCopy]
    public static PooledBuffer CreateCopy(this PooledBuffer value)
    {
        if (value == null)
            return null!;

        return PooledBuffer.CopyFrom(value.ReadOnlySpan);
    }
}
