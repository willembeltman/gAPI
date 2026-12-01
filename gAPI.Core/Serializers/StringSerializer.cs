using gAPI.Core.AttributesSerializers;
using System.Text;

namespace gAPI.Core.Serializers;

public static class StringSerializer
{
    private const int MaxStringBytes = 1024 * 1024 * 1024; // 1 GB

    [IsSerializerRead]
    public static string ReadString(this BinaryReader br, int maxBufferSize)
    {
        var len = br.ReadInt32();
        if (len < 0 || len > MaxStringBytes || len > maxBufferSize)
            throw new Exception("String too big or invalid length");

        var bytes = br.ReadBytes(len);
        if (bytes.Length != len)
            throw new EndOfStreamException("Unexpected end of stream while reading string");

        return Encoding.UTF8.GetString(bytes);
    }

    [IsSerializerWrite]
    public static void WriteString(this BinaryWriter bw, string value)
    {
        var byteCount = Encoding.UTF8.GetByteCount(value);
        if (byteCount > MaxStringBytes)
            throw new Exception("String too big to send");

        bw.Write(byteCount);
        bw.Write(Encoding.UTF8.GetBytes(value));
    }

    [IsSpanSerializerRead]
    public static string ReadString(this ReadOnlySpan<byte> span, ref int offset, int maxBufferSize)
    {
        var len = PrimitivesSpanSerializer.ReadInt32(span, ref offset);
        if (len < 0 || len > MaxStringBytes || len > maxBufferSize)
            throw new Exception("String too big or invalid length");

        var s = Encoding.UTF8.GetString(span.Slice(offset, len));
        offset += len;
        return s;
    }

    [IsSpanSerializerWrite]
    public static void WriteString(this ref Span<byte> span, ref int offset, string value)
    {
        var byteCount = Encoding.UTF8.GetByteCount(value);
        if (byteCount > MaxStringBytes)
            throw new Exception("String too big to send");

        PrimitivesSpanSerializer.WriteInt32(ref span, ref offset, byteCount);
        Encoding.UTF8.GetBytes(value, span.Slice(offset, byteCount));
        offset += byteCount;
    }

    [IsSpanSerializerLength]
    public static int LengthString(ref int offset, string value)
    {
        offset += 4 + Encoding.UTF8.GetByteCount(value);
        return offset;
    }

    [IsMultipartFormDataContentSerializer]
    public static void WriteString(this MultipartFormDataContent content, string name, string value)
    {
        if (value == null)
            return;

        if (Encoding.UTF8.GetByteCount(value) > MaxStringBytes)
            throw new Exception("String too big to send");

        content.Add(new StringContent(value), name);
    }
}
