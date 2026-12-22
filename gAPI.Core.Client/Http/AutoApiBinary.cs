using System.Net;
using System.Net.Http.Headers;
using gAPI.Core.Helpers;

namespace gAPI.Core.Client.Http;

public static class AutoApiBinary
{
    public static HttpContent Content(byte[] value, int maxBytes)
    {
        ArgumentNullException.ThrowIfNull(value);
        return Content((ReadOnlyMemory<byte>)value, maxBytes);
    }

    public static HttpContent Content(ReadOnlyMemory<byte> value, int maxBytes)
    {
        BinaryPayloadChunks.EnsureItemSize(value.Length, maxBytes);
        return Binary(new ReadOnlyMemoryContent(value));
    }

    // The caller owns an upload stream. Disposing HTTP content must not take it away.
    public static HttpContent Content(Stream source) => Binary(new BorrowedStreamContent(source));

    public static async Task<byte[]> ReadBytesAsync(HttpResponseMessage response, int maxBytes, CancellationToken ct)
    {
        response.EnsureSuccessStatusCode();
        if (!HttpBinaryBody.IsBinary(response.Content.Headers.ContentType?.MediaType))
            throw new InvalidDataException("Expected a binary HTTP response.");
        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await HttpBinaryBody.ReadAsync(source, response.Content.Headers.ContentLength, maxBytes, ct).ConfigureAwait(false);
    }

    public static Task<Stream> OwnResponseAsync(HttpResponseMessage response, CancellationToken ct) =>
        OwnResponseAsync(response, ct, null);

    public static async Task<Stream> OwnResponseAsync(HttpResponseMessage response, CancellationToken ct, IAsyncDisposable? inputs)
    {
        try
        {
            response.EnsureSuccessStatusCode();
            if (!HttpBinaryBody.IsBinary(response.Content.Headers.ContentType?.MediaType))
                throw new InvalidDataException("Expected a binary HTTP response.");
            var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            return new OwnedBody(response, body, inputs);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static HttpContent Binary(HttpContent content)
    {
        content.Headers.ContentType = new MediaTypeHeaderValue(HttpBinaryBody.MediaType);
        return content;
    }

    private sealed class BorrowedStreamContent(Stream source) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct) =>
            source.CopyToAsync(stream, ct);

        protected override bool TryComputeLength(out long length)
        {
            length = source.CanSeek ? source.Length - source.Position : 0;
            return source.CanSeek;
        }
    }

    private sealed class OwnedBody(HttpResponseMessage response, Stream body, IAsyncDisposable? inputs) : Stream
    {
        private readonly object disposeGate = new();
        private Task? disposeTask;
        public override bool CanRead => body.CanRead;
        public override bool CanSeek => body.CanSeek;
        public override bool CanWrite => false;
        public override long Length => body.Length;
        public override long Position { get => body.Position; set => body.Position = value; }
        public override int Read(byte[] buffer, int offset, int count) => body.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => body.Read(buffer);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            body.ReadAsync(buffer, offset, count, ct);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            body.ReadAsync(buffer, ct);
        public override long Seek(long offset, SeekOrigin origin) => body.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        private Task GatedClose()
        {
            lock (disposeGate)
                return disposeTask ??= CloseAsync();
        }

        private async Task CloseAsync()
        {
            try { response.Dispose(); }
            finally
            {
                if (inputs != null)
                    await inputs.DisposeAsync().ConfigureAwait(false);
            }
        }

        private static async Task ObserveCloseAsync(Task task)
        {
            try { await task.ConfigureAwait(false); }
            catch { /* DisposeAsync reports cleanup errors. */ }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _ = ObserveCloseAsync(GatedClose());
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await GatedClose().ConfigureAwait(false);
            GC.SuppressFinalize(this);
        }
    }
}
