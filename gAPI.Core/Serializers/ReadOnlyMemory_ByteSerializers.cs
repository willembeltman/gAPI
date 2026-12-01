using gAPI.Core.AttributesSerializers;
using System.Runtime.InteropServices;

namespace gAPI.Core.Serializers;

public static class ReadOnlyMemory_ByteSerializers
{
    private const int MaxByteLength = 1024 * 1024 * 1024; // 1 GB

    [IsSerializerRead]
    public static ReadOnlyMemory<byte> ReadByteReadOnlyMemory(this BinaryReader br, int maxBufferSize)
    {
        var len = br.ReadInt32();
        if (len < 0 || len > MaxByteLength || len > maxBufferSize)
            throw new Exception("Array too big or invalid length");

        var bytes = br.ReadBytes(len);
        if (bytes.Length != len)
            throw new EndOfStreamException("Unexpected end of stream while reading ReadOnlyMemory<byte>");

        return new ReadOnlyMemory<byte>(bytes);
    }

    [IsSerializerWrite]
    public static void WriteByteReadOnlyMemory(this BinaryWriter bw, ReadOnlyMemory<byte> value)
    {
        if (value.Length > MaxByteLength)
            throw new Exception("Array too big to send");

        bw.Write(value.Length);
        bw.Write(value.Span);
    }

    [IsSpanSerializerRead]
    public static ReadOnlyMemory<byte> ReadByteReadOnlyMemory(ReadOnlySpan<byte> span, ref int offset, int maxBufferSize)
    {
        var byteCount = PrimitivesSpanSerializer.ReadInt32(span, ref offset);
        if (byteCount < 0 || byteCount > MaxByteLength || byteCount > maxBufferSize)
            throw new Exception("Array too big or invalid length");

        var res = new ReadOnlyMemory<byte>(span.Slice(offset, byteCount).ToArray());
        offset += byteCount;
        return res;
    }

    [IsSpanSerializerWrite]
    public static void WriteByteReadOnlyMemory(ref Span<byte> span, ref int offset, ReadOnlyMemory<byte> value)
    {
        var byteCount = value.Length;
        if (byteCount > MaxByteLength)
            throw new Exception("Array too big to send");

        PrimitivesSpanSerializer.WriteInt32(ref span, ref offset, byteCount);
        value.Span.CopyTo(span.Slice(offset, byteCount));
        offset += byteCount;
    }

    [IsSpanSerializerLength]
    public static void LengthByteReadOnlyMemory(ref int offset, ReadOnlyMemory<byte> value)
    {
        if (value.Length > MaxByteLength)
            throw new Exception("Array too big to send");

        var byteCount = value.Length;
        PrimitivesSpanSerializer.LengthInt32(ref offset, byteCount);
        offset += byteCount;
    }

    [IsMultipartFormDataContentSerializer]
    public static void WriteByteReadOnlyMemory(this MultipartFormDataContent content, string name, ReadOnlyMemory<byte> value)
    {
        if (value.Length > MaxByteLength)
            throw new Exception("Array too big to send");

        // Gebruik het onderliggende array zonder kopie als dat beschikbaar is, anders ToArray()
        var bytes = MemoryMarshal.TryGetArray(value, out var segment) && segment.Offset == 0 && segment.Count == segment.Array!.Length
            ? segment.Array
            : value.ToArray();

        content.Add(new ByteArrayContent(bytes), name, "file");
    }
}
