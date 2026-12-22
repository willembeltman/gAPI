using gAPI.Core.Delegates;
using gAPI.Core.Ids;

namespace gAPI.Core.Client.Interfaces;

public interface IClientAuthenticatedHttpClient : IDisposable
{
    event StateChangedHandler? OnStateHasChanged;

    int MaxBinaryItemBytes => gAPI.Core.Helpers.BinaryPayloadChunks.DefaultMaxItemBytes;
    SessionId SessionId { get; }
    UserId? UserId { get; }
    Uri? BaseUri { get; }
    string GetClientPath() => "/";

    Task<bool?> IsAuthenticatedAsync(CancellationToken ct = default);

    bool IsStateDataChanged();
    Task<string> GetStateDataAsync(bool force = false, CancellationToken ct = default);
    Task UpdateStateDataAsync(string? stateData, CancellationToken ct);

    Task<Stream> GetStreamAsync(string url, CancellationToken ct);
    Task<HttpResponseMessage> GetAsync(string path, CancellationToken ct);
    Task<HttpResponseMessage> PostAsync(string path, MultipartFormDataContent content, CancellationToken ct);
    Task<HttpResponseMessage> OpenStreamingResponseAsync(string path, MultipartFormDataContent? content, CancellationToken ct) =>
        content is null ? GetAsync(path, ct) : PostAsync(path, content, ct);
    Task<HttpResponseMessage> OpenBinaryResponseAsync(HttpMethod method, string path, HttpContent? content, bool acceptBinary, CancellationToken ct) =>
        throw new NotSupportedException("This authenticated HTTP client does not support binary bodies.");

    Task<HttpResponseMessage> PutAsync(string path, MultipartFormDataContent content, CancellationToken ct);
    Task<HttpResponseMessage> DeleteAsync(string path, CancellationToken ct);
}