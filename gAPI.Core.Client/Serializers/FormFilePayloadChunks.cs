using gAPI.Core.Helpers;
using Microsoft.AspNetCore.Http;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;

#if FORMFILE_SERVER
using gAPI.Core.Serializers;
namespace gAPI.Core.Server.Serializers;
#else
namespace gAPI.Core.Serializers;
#endif

public static class FormFilePayloadChunks
{
    public static void EnsureFileSize(IFormFile? file, int maxItemBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxItemBytes);
        if (file is not null && (file.Length < 0 || file.Length > maxItemBytes))
            throw new InvalidDataException("The file is larger than the configured item limit.");
    }

    // One bounded metadata packet (including the declared file length), then raw content packets.
    // -1 represents a null optional file; zero represents a real empty file.
    public static async IAsyncEnumerable<ReadOnlyMemory<byte>> Encode(IFormFile? file, int maxPackageBytes, int maxItemBytes, [EnumeratorCancellation] CancellationToken ct)
    {
        EnsureFileSize(file, maxItemBytes);
        var budget = BinaryPayloadChunks.PacketBudget(maxPackageBytes);
        ct.ThrowIfCancellationRequested();

        if (file is null)
        {
            var empty = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(empty, -1);
            yield return empty;
            yield break;
        }

        var metadata = new ServerFormFile
        {
            Headers = file.Headers,
            Name = file.Name,
            FileName = file.FileName,
            ContentType = file.ContentType,
            ContentDisposition = file.ContentDisposition
        };
        var metadataLength = sizeof(int);
        IFormFileSerializer.GetMessageLength(ref metadataLength, metadata);
        if (metadataLength > budget || metadataLength < sizeof(int))
            throw new InvalidDataException("The form file metadata exceeds the configured packet limit.");
        using var metadataStream = new MemoryStream(metadataLength);
        using (var writer = new BinaryWriter(metadataStream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(checked((int)file.Length));
            IFormFileSerializer.Write(writer, metadata);
        }
        if (metadataStream.Length > budget)
            throw new InvalidDataException("The form file metadata exceeds the configured packet limit.");
        yield return metadataStream.ToArray();

        using var source = file.OpenReadStream();
        var remaining = file.Length;
        var buffer = new byte[Math.Min(budget, (int)Math.Max(1L, remaining))];
        while (remaining > 0)
        {
            var count = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), ct).ConfigureAwait(false);
            if (count == 0)
                throw new EndOfStreamException("The form file ended before its declared length.");
            remaining -= count;
            yield return buffer.AsMemory(0, count);
        }
        if (await source.ReadAsync(buffer.AsMemory(0, 1), ct).ConfigureAwait(false) != 0)
            throw new InvalidDataException("The form file exceeds its declared length.");
    }

    public static async Task<IFormFile?> Decode(IAsyncEnumerable<ReadOnlyMemory<byte>> packets, int maxPackageBytes, int maxItemBytes, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxItemBytes);
        var budget = BinaryPayloadChunks.PacketBudget(maxPackageBytes);
        await using var enumerator = packets.GetAsyncEnumerator(ct);
        if (!await enumerator.MoveNextAsync().ConfigureAwait(false))
            throw new EndOfStreamException("The form file metadata was not received.");

        var metadata = enumerator.Current;
        if (metadata.Length < sizeof(int) || metadata.Length > budget)
            throw new InvalidDataException("Invalid form file metadata length.");
        var length = BinaryPrimitives.ReadInt32LittleEndian(metadata.Span);
        if (length == -1)
        {
            if (metadata.Length != sizeof(int) || await enumerator.MoveNextAsync().ConfigureAwait(false))
                throw new InvalidDataException("A null form file must not contain data.");
            return null;
        }
        if (length < 0 || length > maxItemBytes)
            throw new InvalidDataException("The form file exceeds the configured item limit.");

        using var source = new MemoryStream(metadata[sizeof(int)..].ToArray());
        using var reader = new BinaryReader(source);
        var result = (ServerFormFile)IFormFileSerializer.ReadIFormFile(reader, budget);
        if (result.Length != 0 || source.Position != source.Length)
            throw new InvalidDataException("Invalid form file metadata.");

        var data = length == 0 ? [] : GC.AllocateUninitializedArray<byte>(length);
        var written = 0;
        while (await enumerator.MoveNextAsync().ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            var chunk = enumerator.Current;
            if (chunk.IsEmpty || chunk.Length > budget || chunk.Length > length - written)
                throw new InvalidDataException("Invalid form file content packet.");
            chunk.CopyTo(data.AsMemory(written));
            written += chunk.Length;
        }
        ct.ThrowIfCancellationRequested();
        if (written != length)
            throw new EndOfStreamException("The form file ended before its declared length.");

        result.Buffer = data;
        result.Length = length;
        return result;
    }
}
