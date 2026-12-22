using gAPI.Core.AttributesSerializers;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using System.Net.Http.Headers;

namespace gAPI.Core.Serializers;

public static class IFormFileSerializer
{
    public const ushort Magic = 0x4741;
    public const uint TypeId = 0x13370001;
    public const uint SchemaHash = 0x13370001;

    [IsSerializerWrite]
    public static void Write(this BinaryWriter ___writer, IFormFile formFile)
    {
        ___writer.Write(Magic);
        ___writer.Write(TypeId);
        ___writer.Write(SchemaHash);

        ___writer.Write(formFile.Headers.Keys.Count);
        foreach (var key in formFile.Headers.Keys)
        {
            var value = formFile.Headers[key];
            ___writer.Write(key != null);
            if (key != null)
                StringSerializer.WriteString(___writer, key);
            StringSerializer.WriteString(___writer, value.ToString());
        }

        StringSerializer.WriteString(___writer, formFile.ContentType ?? string.Empty);
        StringSerializer.WriteString(___writer, formFile.ContentDisposition ?? string.Empty);
        StringSerializer.WriteString(___writer, formFile.Name ?? string.Empty);
        StringSerializer.WriteString(___writer, formFile.FileName ?? string.Empty);

        using var stream = formFile.OpenReadStream();
        if (stream.Length > int.MaxValue)
            throw new Exception("File too big to send");

        ___writer.Write((int)stream.Length);
        stream.CopyTo(___writer.BaseStream);
    }

    [IsSerializerRead]
    public static IFormFile ReadIFormFile(this BinaryReader ___reader, int maxBufferSize)
    {
        var magicCheck = ___reader.ReadUInt16();
        if (magicCheck != Magic) throw new InvalidDataException($"magic does not match, expected: `0x{Magic:X4}`, got: `0x{magicCheck:X4}`");
        var typeIdCheck = ___reader.ReadUInt32();
        if (typeIdCheck != TypeId) throw new InvalidDataException($"TypeIdCheck does not match, expected: `0x{TypeId:X8}`, got: `0x{typeIdCheck:X8}`");
        var schemaHashCheck = ___reader.ReadUInt32();
        if (schemaHashCheck != SchemaHash) throw new InvalidDataException($"SchemaHashCheck does not match, expected: `0x{SchemaHash:X8}`, got: `0x{schemaHashCheck:X8}`");

        var obj = new ServerFormFile();
        var keyCount = ___reader.ReadInt32();
        if (keyCount < 0 || keyCount > maxBufferSize)
            throw new Exception("Invalid header count");

        for (int i = 0; i < keyCount; i++)
        {
            var key = ___reader.ReadBoolean()
                ? StringSerializer.ReadString(___reader, maxBufferSize)
                : throw new Exception("Cannot read the key");
            var value = StringSerializer.ReadString(___reader, maxBufferSize);
            obj.Headers[key] = new StringValues(value);
        }

        obj.ContentType = StringSerializer.ReadString(___reader, maxBufferSize);
        obj.ContentDisposition = StringSerializer.ReadString(___reader, maxBufferSize);
        obj.Name = StringSerializer.ReadString(___reader, maxBufferSize);
        obj.FileName = StringSerializer.ReadString(___reader, maxBufferSize);

        obj.Buffer = ByteArraySerializer.ReadByteArray(___reader, maxBufferSize);
        obj.Length = obj.Buffer.Length;
        return obj;
    }

    [IsSpanSerializerWrite]
    public static void Write(this ref Span<byte> span, ref int offset, IFormFile formFile)
    {
        PrimitivesSpanSerializer.WriteUShort(ref span, ref offset, Magic);
        PrimitivesSpanSerializer.WriteUInt(ref span, ref offset, TypeId);
        PrimitivesSpanSerializer.WriteUInt(ref span, ref offset, SchemaHash);

        PrimitivesSpanSerializer.WriteInt32(ref span, ref offset, formFile.Headers.Keys.Count);
        foreach (var key in formFile.Headers.Keys)
        {
            var value = formFile.Headers[key];

            PrimitivesSpanSerializer.WriteBoolean(ref span, ref offset, key != null);
            if (key != null)
                StringSerializer.WriteString(ref span, ref offset, key);
            StringSerializer.WriteString(ref span, ref offset, value.ToString());
        }

        StringSerializer.WriteString(ref span, ref offset, formFile.ContentType ?? string.Empty);
        StringSerializer.WriteString(ref span, ref offset, formFile.ContentDisposition ?? string.Empty);
        StringSerializer.WriteString(ref span, ref offset, formFile.Name ?? string.Empty);
        StringSerializer.WriteString(ref span, ref offset, formFile.FileName ?? string.Empty);

        using var stream = formFile.OpenReadStream();
        if (stream is MemoryStream ms && ms.TryGetBuffer(out var arraySegment))
        {
            var memory = arraySegment.AsMemory(0, (int)ms.Length);
            ReadOnlyMemory_ByteSerializers.WriteByteReadOnlyMemory(ref span, ref offset, memory);
        }
        else
        {
            var buffer = new byte[stream.Length];
            stream.ReadExactly(buffer);
            ByteArraySerializer.Write(ref span, ref offset, buffer);
        }
    }

    [IsSpanSerializerRead]
    public static IFormFile ReadIFormFile(this ReadOnlySpan<byte> span, ref int offset, int maxBufferSize)
    {
        var magicCheck = PrimitivesSpanSerializer.ReadUShort(span, ref offset);
        if (magicCheck != Magic) throw new InvalidDataException($"magic does not match, expected: `0x{Magic:X4}`, got: `0x{magicCheck:X4}`");
        var typeIdCheck = PrimitivesSpanSerializer.ReadUInt(span, ref offset);
        if (typeIdCheck != TypeId) throw new InvalidDataException($"TypeIdCheck does not match, expected: `0x{TypeId:X8}`, got: `0x{typeIdCheck:X8}`");
        var schemaHashCheck = PrimitivesSpanSerializer.ReadUInt(span, ref offset);
        if (schemaHashCheck != SchemaHash) throw new InvalidDataException($"SchemaHashCheck does not match, expected: `0x{SchemaHash:X8}`, got: `0x{schemaHashCheck:X8}`");

        var obj = new ServerFormFile();
        var keyCount = PrimitivesSpanSerializer.ReadInt32(span, ref offset);
        if (keyCount < 0 || keyCount > maxBufferSize)
            throw new Exception("Invalid header count");

        for (int i = 0; i < keyCount; i++)
        {
            var key = PrimitivesSpanSerializer.ReadBoolean(span, ref offset) == false
                ? throw new Exception("Cannot read key")
                : StringSerializer.ReadString(span, ref offset, maxBufferSize);
            var value = StringSerializer.ReadString(span, ref offset, maxBufferSize);
            obj.Headers[key] = new StringValues(value);
        }

        obj.ContentType = StringSerializer.ReadString(span, ref offset, maxBufferSize);
        obj.ContentDisposition = StringSerializer.ReadString(span, ref offset, maxBufferSize);
        obj.Name = StringSerializer.ReadString(span, ref offset, maxBufferSize);
        obj.FileName = StringSerializer.ReadString(span, ref offset, maxBufferSize);

        obj.Buffer = ByteArraySerializer.ReadByteArray(span, ref offset, maxBufferSize);
        obj.Length = obj.Buffer.Length;
        return obj;
    }

    [IsSpanSerializerLength]
    public static int GetMessageLength(ref int offset, IFormFile formFile)
    {
        offset += 2 + 4 + 4; // Magic + TypeId + SchemaHash

        offset += 4; // Headers count
        foreach (var key in formFile.Headers.Keys)
        {
            var value = formFile.Headers[key];

            offset += 1;
            if (key != null)
                StringSerializer.LengthString(ref offset, key);
            StringSerializer.LengthString(ref offset, value.ToString());
        }

        StringSerializer.LengthString(ref offset, formFile.ContentType ?? string.Empty);
        StringSerializer.LengthString(ref offset, formFile.ContentDisposition ?? string.Empty);
        StringSerializer.LengthString(ref offset, formFile.Name ?? string.Empty);
        StringSerializer.LengthString(ref offset, formFile.FileName ?? string.Empty);

        offset += 4 + Convert.ToInt32(formFile.Length);
        return offset;
    }

    [IsMultipartFormDataContentSerializer]
    public static void Write(MultipartFormDataContent content, string propertyName, IFormFile? value)
    {
        if (value == null)
            return;

        var fileContent = new StreamContent(value.OpenReadStream());
        if (!string.IsNullOrWhiteSpace(value.ContentType))
            fileContent.Headers.ContentType = new MediaTypeHeaderValue(value.ContentType);

        content.Add(fileContent, propertyName, value.FileName);
    }
}

public class ServerFormFile : IFormFile
{
    public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
    public string ContentType { get; set; } = string.Empty;
    public string ContentDisposition { get; set; } = string.Empty;
    public long Length { get; set; }
    public string Name { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public byte[] Buffer { get; set; } = [];

    public Stream OpenReadStream() => new MemoryStream(Buffer);

    public void CopyTo(Stream target) => target.Write(Buffer, 0, Buffer.Length);

    public async Task CopyToAsync(Stream target, CancellationToken cancellationToken = default) =>
        await target.WriteAsync(Buffer, 0, Buffer.Length, cancellationToken);
}
