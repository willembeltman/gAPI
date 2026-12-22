using System.Runtime.CompilerServices;
using gAPI.Core.Helpers;
using gAPI.Core.Server.Config;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace gAPI.Core.Server.Http;

public static class AutoApiBinary
{
    public static async IAsyncEnumerable<T> LimitItems<T>(
        IAsyncEnumerable<T> items, Func<T, int> size, int maxBytes,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var item in items.WithCancellation(ct).ConfigureAwait(false))
        {
            BinaryPayloadChunks.EnsureItemSize(size(item), maxBytes);
            yield return item;
        }
    }

    public static bool WantsBinary(HttpRequest request) =>
        request.GetTypedHeaders().Accept?.Any(value =>
            HttpBinaryBody.IsBinary(value.MediaType.Value) && value.Quality.GetValueOrDefault(1) > 0) == true;

    public static Stream OpenBody(HttpRequest request)
    {
        if (!HttpBinaryBody.IsBinary(request.ContentType))
            throw new BadHttpRequestException("Expected application/octet-stream.", StatusCodes.Status415UnsupportedMediaType);
        return request.Body;
    }

    public static async Task<byte[]> ReadBodyAsync(HttpRequest request, string field, CancellationToken ct)
    {
        if (request.HasFormContentType)
        {
            var form = await request.ReadFormAsync(ct).ConfigureAwait(false);
            return await ReadFormFileAsync(form.Files.GetFile(field), request, ct).ConfigureAwait(false);
        }

        var source = OpenBody(request);
        var maxBytes = MaxItemBytes(request);
        var limit = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limit is { IsReadOnly: false })
            limit.MaxRequestBodySize = Math.Min(limit.MaxRequestBodySize ?? maxBytes, maxBytes);
        return await ReadAsync(source, request.ContentLength, maxBytes, ct).ConfigureAwait(false);
    }

    public static async Task<byte[]> ReadFormFileAsync(IFormFile? file, HttpRequest request, CancellationToken ct)
    {
        if (file is null)
            throw new BadHttpRequestException("The binary form field is missing.", StatusCodes.Status400BadRequest);
        await using var source = file.OpenReadStream();
        return await ReadAsync(source, file.Length, MaxItemBytes(request), ct).ConfigureAwait(false);
    }

    public static int MaxItemBytes(HttpRequest request) =>
        request.HttpContext.RequestServices.GetService<ServerConfig>()?.MaxBinaryItemBytes ??
        request.HttpContext.RequestServices.GetRequiredService<IConfiguration>()
            .GetValue("MaxBinaryItemBytes", BinaryPayloadChunks.DefaultMaxItemBytes);

    private static async Task<byte[]> ReadAsync(Stream source, long? length, int maxBytes, CancellationToken ct)
    {
        try
        {
            return await HttpBinaryBody.ReadAsync(source, length, maxBytes, ct).ConfigureAwait(false);
        }
        catch (InvalidDataException ex)
        {
            throw new BadHttpRequestException(ex.Message, StatusCodes.Status413RequestEntityTooLarge, ex);
        }
        catch (EndOfStreamException ex)
        {
            throw new BadHttpRequestException("Incomplete binary request body.", StatusCodes.Status400BadRequest, ex);
        }
    }
}
