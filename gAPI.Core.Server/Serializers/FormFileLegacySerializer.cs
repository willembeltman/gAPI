using gAPI.Core.Serializers;
using Microsoft.AspNetCore.Http;

namespace gAPI.Core.Server.Serializers;

/// <summary>Unambiguous server-side access to the original inline form file format.</summary>
public static class FormFileLegacySerializer
{
    public static IFormFile? Read(ReadOnlySpan<byte> span, ref int offset, int maxBufferSize, bool nullable)
    {
        if (nullable && !PrimitivesSpanSerializer.ReadBoolean(span, ref offset))
            return null;
        return IFormFileSerializer.ReadIFormFile(span, ref offset, maxBufferSize);
    }

    public static void Write(ref Span<byte> span, ref int offset, IFormFile? file, bool nullable)
    {
        if (nullable)
        {
            PrimitivesSpanSerializer.WriteBoolean(ref span, ref offset, file is not null);
            if (file is null)
                return;
        }
        ArgumentNullException.ThrowIfNull(file);
        IFormFileSerializer.Write(ref span, ref offset, file);
    }

    public static void Length(ref int offset, IFormFile? file, bool nullable)
    {
        if (nullable)
        {
            PrimitivesSpanSerializer.LengthBoolean(ref offset, file is not null);
            if (file is null)
                return;
        }
        ArgumentNullException.ThrowIfNull(file);
        IFormFileSerializer.GetMessageLength(ref offset, file);
    }
}
