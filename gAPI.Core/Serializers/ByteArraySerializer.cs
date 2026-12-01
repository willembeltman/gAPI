using gAPI.Core.AttributesSerializers;

namespace gAPI.Core.Serializers;

public static class ByteArraySerializer
{
    private const int MaxByteArrayLength = 1024 * 1024 * 1024; // 1 GB

    [IsSerializerRead]
    public static byte[] ReadByteArray(this BinaryReader br, int maxBufferSize)
    {
        var len = br.ReadInt32();
        if (len < 0 || len > MaxByteArrayLength || len > maxBufferSize)
            throw new Exception("Array too big or invalid length");

        var bytes = br.ReadBytes(len);
        if (bytes.Length != len)
            throw new EndOfStreamException("Unexpected end of stream while reading byte array");

        return bytes;
    }

    [IsSerializerWrite]
    public static void Write(this BinaryWriter bw, byte[] value)
    {
        if (value.Length > MaxByteArrayLength)
            throw new Exception("Array too big to send");

        bw.Write(value.Length);
        bw.Write(value);
    }

    [IsSpanSerializerRead]
    public static byte[] ReadByteArray(this ReadOnlySpan<byte> span, ref int offset, int maxBufferSize)
    {
        var byteCount = PrimitivesSpanSerializer.ReadInt32(span, ref offset);
        if (byteCount < 0 || byteCount > MaxByteArrayLength || byteCount > maxBufferSize)
            throw new Exception("Array too big or invalid length");

        var res = span.Slice(offset, byteCount).ToArray();
        offset += byteCount;
        return res;
    }

    [IsSpanSerializerWrite]
    public static void Write(this ref Span<byte> span, ref int offset, byte[] value)
    {
        var byteCount = value.Length;
        if (byteCount > MaxByteArrayLength)
            throw new Exception("Array too big to send");

        PrimitivesSpanSerializer.WriteInt32(ref span, ref offset, byteCount);
        value.CopyTo(span.Slice(offset, byteCount));
        offset += byteCount;
    }

    [IsSpanSerializerLength]
    public static int Length(ref int offset, byte[] value)
    {
        offset += 4 + value.Length;
        return offset;
    }

    [IsMultipartFormDataContentSerializer]
    public static void Write(this MultipartFormDataContent content, string name, byte[] value)
    {
        if (value == null)
            return;

        if (value.Length > MaxByteArrayLength)
            throw new Exception("Array too big to send");

        content.Add(new ByteArrayContent(value), name, "file");
    }
}
