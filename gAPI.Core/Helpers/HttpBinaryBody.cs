namespace gAPI.Core.Helpers;

public static class HttpBinaryBody
{
    public const string MediaType = "application/octet-stream";

    public static bool IsBinary(string? contentType) =>
        contentType?.Split(';', 2)[0].Trim().Equals(MediaType, StringComparison.OrdinalIgnoreCase) == true;

    public static async Task<byte[]> ReadAsync(Stream source, long? contentLength, int maxBytes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        if (contentLength < 0 || contentLength > maxBytes)
            throw TooLarge(maxBytes);

        if (contentLength is { } knownLength)
        {
            var data = GC.AllocateUninitializedArray<byte>((int)knownLength);
            await source.ReadExactlyAsync(data.AsMemory(), ct).ConfigureAwait(false);
            byte[] extra = new byte[1];
            if (await source.ReadAsync(extra.AsMemory(), ct).ConfigureAwait(false) != 0)
                throw new InvalidDataException("The binary body is longer than its declared length.");
            return data;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[32 * 1024];
        while (true)
        {
            var read = await source.ReadAsync(chunk.AsMemory(), ct).ConfigureAwait(false);
            if (read == 0) return buffer.ToArray();
            if (read > maxBytes - buffer.Length) throw TooLarge(maxBytes);
            buffer.Write(chunk, 0, read);
        }
    }

    private static InvalidDataException TooLarge(int maxBytes) =>
        new($"Binary body exceeds the {maxBytes:N0}-byte item limit. Use a Stream for larger transfers.");
}
