//using gAPI.Core.Attributes;
//using gAPI.Core.AttributesSerializers;
//using System.Text;
//using System.Text.Json;

//namespace gAPI.Core.Serializers;

//public static class Dictionary_String_NullableString_Serializer
//{
//    private static readonly JsonSerializerOptions SafeOptions = new()
//    {
//        MaxDepth = 16 // Voorkomt StackOverflowExceptions bij kwaadaardige/diep geneste JSON
//    };

//    [IsSpanSerializerWrite]
//    public static void WriteDictionary_String_NullableString(ref Span<byte> span, ref int offset, Dictionary<string, string?> value)
//    {
//        if (value == null)
//        {
//            BitConverter.TryWriteBytes(span.Slice(offset, 4), -1);
//            offset += 4;
//            return;
//        }

//        // 1. Serialize naar JSON bytes
//        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(value);
//        int length = jsonBytes.Length;

//        // 2. Schrijf de lengte van de byte-array weg (4 bytes int)
//        BitConverter.TryWriteBytes(span.Slice(offset, 4), length);
//        offset += 4;

//        // 3. Schrijf de daadwerkelijke JSON bytes in de span
//        jsonBytes.CopyTo(span.Slice(offset, length));
//        offset += length;
//    }

//    [IsSpanSerializerRead]
//    public static Dictionary<string, string?> ReadDictionary_String_NullableString(ReadOnlySpan<byte> span, ref int offset, int maxBufferSize)
//    {
//        // 1. Controleer of er nog 4 bytes beschikbaar zijn voor de lengte
//        if (offset + 4 > span.Length)
//        {
//            throw new ArgumentOutOfRangeException(nameof(offset), "Onvoldoende bytes beschikbaar om de lengte te lezen.");
//        }

//        int length = BitConverter.ToInt32(span.Slice(offset, 4));
//        offset += 4;

//        if (length == -1)
//        {
//            return null!;
//        }

//        // 2. Valideer de lengte tegen maxBufferSize en de resterende span-grootte
//        if (length < 0 || length > maxBufferSize)
//        {
//            throw new InvalidOperationException($"JSON payload grootte ({length} bytes) overschrijdt het toegestane maximum van {maxBufferSize} bytes.");
//        }

//        if (offset + length > span.Length)
//        {
//            throw new ArgumentOutOfRangeException(nameof(length), "De opgegeven JSON lengte is groter dan de resterende data in de span.");
//        }

//        // 3. Lees de JSON bytes uit de span en deserialiseer
//        ReadOnlySpan<byte> jsonSpan = span.Slice(offset, length);
//        offset += length;

//        return JsonSerializer.Deserialize<Dictionary<string, string?>>(jsonSpan, SafeOptions) ?? new Dictionary<string, string?>();
//    }

//    [IsSerializerRead]
//    public static Dictionary<string, string?> ReadDictionary_String_NullableString(this BinaryReader br, int maxBufferSize)
//    {
//        int length = br.ReadInt32();

//        if (length == -1)
//        {
//            return null!;
//        }

//        // 1. Controleer of de lengte geldig is en niet groter dan maxBufferSize
//        if (length < 0 || length > maxBufferSize)
//        {
//            throw new InvalidOperationException($"JSON payload grootte ({length} bytes) overschrijdt het toegestane maximum van {maxBufferSize} bytes.");
//        }

//        // 2. Controleer bij seekable streams direct of er genoeg bytes over zijn
//        if (br.BaseStream.CanSeek && (br.BaseStream.Length - br.BaseStream.Position) < length)
//        {
//            throw new EndOfStreamException("Onvoldoende bytes beschikbaar in de stream om de JSON payload te lezen.");
//        }

//        byte[] jsonBytes = br.ReadBytes(length);

//        // 3. Controleer of alle verwachte bytes daadwerkelijk zijn gelezen
//        if (jsonBytes.Length < length)
//        {
//            throw new EndOfStreamException($"Onverwacht einde van de stream: {jsonBytes.Length} van de verwachte {length} bytes gelezen.");
//        }

//        return JsonSerializer.Deserialize<Dictionary<string, string?>>(jsonBytes, SafeOptions) ?? new Dictionary<string, string?>();
//    }

//    [IsSerializerWrite]
//    public static void WriteDictionary_String_NullableString(this BinaryWriter bw, Dictionary<string, string?> value)
//    {
//        if (value == null)
//        {
//            bw.Write(-1);
//            return;
//        }

//        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(value);
//        bw.Write(jsonBytes.Length);
//        bw.Write(jsonBytes);
//    }

//    [IsComparer]
//    public static bool IsDifferentDictionary_String_NullableString(this Dictionary<string, string?> value, Dictionary<string, string?> otherValue)
//    {
//        if (ReferenceEquals(value, otherValue)) return false;
//        if (value == null || otherValue == null) return true;
//        if (value.Count != otherValue.Count) return true;

//        // Omdat waarden in de dictionary primitives, strings of JsonElements kunnen zijn,
//        // is een JSON-string vergelijking hier de meest veilige en waterdichte fallback.
//        string json1 = JsonSerializer.Serialize(value);
//        string json2 = JsonSerializer.Serialize(otherValue);
//        return json1 != json2;
//    }

//    [IsCreateCopy]
//    public static Dictionary<string, string?> CreateCopyDictionary_String_NullableString(this Dictionary<string, string?> value)
//    {
//        return value == null ? null! : new Dictionary<string, string?>(value);
//    }

//    [IsSpanSerializerLength]
//    public static int GetLengthDictionary_String_NullableString(ref int offset, Dictionary<string, string?> value)
//    {
//        if (value == null)
//        {
//            offset += 4; // Alleen de -1 int lengte indicator
//            return offset;
//        }

//        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(value);
//        offset += 4 + jsonBytes.Length; // 4 bytes voor de lengte + de JSON data zelf
//        return offset;
//    }

//    [IsMultipartFormDataContentSerializer]
//    public static void WriteDictionary_String_NullableString(this MultipartFormDataContent content, string propertyName, Dictionary<string, string?> value)
//    {
//        string jsonString = value != null ? JsonSerializer.Serialize(value) : "{}";
//        content.Add(new StringContent(jsonString, Encoding.UTF8, "application/json"), propertyName);
//    }
//}
