using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using gAPI.Core.Client.Interfaces;
using Microsoft.Extensions.Logging;

namespace gAPI.Core.Client.Http;

/// <summary>
/// Native authentication cookie persistence. The host supplies protected storage;
/// the handler never persists credentials, client state, or unrelated cookies.
/// </summary>
public sealed class PersistentAuthenticationCookieHandler : DelegatingHandler
{
    private const string CookieName = "AuthenticationToken";
    private readonly Uri _origin;
    private readonly string _storageKey;
    private readonly IAuthenticationCookieStore _store;
    private readonly ILogger<PersistentAuthenticationCookieHandler> _logger;
    private readonly CookieContainer _cookies = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _loaded;
    private string? _persisted;
    private bool _storageDirty;
    private readonly bool _canPersist;

    public PersistentAuthenticationCookieHandler(
        Uri endpoint,
        string endpointName,
        IAuthenticationCookieStore store,
        ILogger<PersistentAuthenticationCookieHandler> logger)
    {
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme is not ("http" or "https"))
            throw new ArgumentException("Expected an HTTP(S) authentication endpoint.", nameof(endpoint));

        _origin = new Uri(endpoint.GetLeftPart(UriPartial.Authority) + "/");
        _storageKey = "gapi-auth-cookie-v1-" + Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(_origin.AbsoluteUri + "\n" + endpointName)));
        _store = store;
        _logger = logger;
        // Development HTTP is supported only on loopback. Never restore a
        // persisted authentication cookie over an unencrypted remote connection.
        _canPersist = _origin.Scheme == "https" || _origin.IsLoopback;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.RequestUri is not { IsAbsoluteUri: true } uri ||
            !string.Equals(uri.GetLeftPart(UriPartial.Authority), _origin.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
            return await base.SendAsync(request, ct).ConfigureAwait(false);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_loaded)
                await RestoreAsync(ct).ConfigureAwait(false);

            if (_persisted != null && _cookies.GetCookies(_origin)[CookieName] is null)
                await PersistAsync().ConfigureAwait(false);

            var header = _cookies.GetCookieHeader(uri);
            if (header.Length > 0 && !request.Headers.Contains("Cookie"))
                request.Headers.TryAddWithoutValidation("Cookie", header);
        }
        finally
        {
            _gate.Release();
        }

        var response = await base.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.Headers.TryGetValues("Set-Cookie", out var headers))
            return response;

        // Once the server has replied, persist its cookie update even if the
        // original request was cancelled. A logout deletion must not be skipped.
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var authenticationChanged = false;
            foreach (var header in headers)
            {
                if (header.TrimStart().StartsWith(CookieName + "=", StringComparison.Ordinal))
                    authenticationChanged = true;

                try { _cookies.SetCookies(uri, header); }
                catch (CookieException)
                {
                    _logger.LogWarning("A cookie from the authentication endpoint was invalid.");
                }
            }

            if (authenticationChanged || _storageDirty)
                await PersistAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        return response;
    }

    private async Task RestoreAsync(CancellationToken ct)
    {
        if (!_canPersist)
        {
            _loaded = true;
            return;
        }

        try
        {
            var stored = await _store.GetAsync(_storageKey).WaitAsync(ct).ConfigureAwait(false);
            if (stored != null)
            {
                var parts = stored.Split('|', 3);
                if (parts.Length == 3 &&
                    long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) &&
                    seconds > DateTimeOffset.UtcNow.ToUnixTimeSeconds() &&
                    seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds() &&
                    parts[1] is "0" or "1" &&
                    (parts[1] != "1" || _origin.Scheme == "https") &&
                    !string.IsNullOrEmpty(parts[2]))
                {
                    _cookies.Add(_origin, new Cookie(CookieName, parts[2], "/")
                    {
                        HttpOnly = true,
                        Secure = parts[1] == "1",
                        Expires = DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime
                    });
                    _persisted = stored;
                }
                else
                {
                    await _store.RemoveAsync(_storageKey).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Do not log storage errors or contents: either can contain secrets.
            _logger.LogWarning("The protected authentication cookie could not be restored.");
            _storageDirty = true;
        }

        _loaded = true;
    }

    private async Task PersistAsync()
    {
        if (!_canPersist)
            return;

        var cookie = _cookies.GetCookies(_origin)[CookieName];
        string? value = null;
        if (cookie is { HttpOnly: true, Expired: false, Path: "/" } &&
            cookie.Expires != DateTime.MinValue &&
            cookie.Expires.ToUniversalTime() > DateTime.UtcNow &&
            string.Equals(cookie.Domain.TrimStart('.'), _origin.IdnHost, StringComparison.OrdinalIgnoreCase))
        {
            var expires = new DateTimeOffset(cookie.Expires.ToUniversalTime()).ToUnixTimeSeconds();
            value = expires.ToString(CultureInfo.InvariantCulture) + "|" + (cookie.Secure ? "1" : "0") + "|" + cookie.Value;
        }

        if (!_storageDirty && string.Equals(value, _persisted, StringComparison.Ordinal))
            return;

        try
        {
            if (value is null)
                await _store.RemoveAsync(_storageKey).ConfigureAwait(false);
            else
                await _store.SetAsync(_storageKey, value).ConfigureAwait(false);

            _persisted = value;
            _storageDirty = false;
        }
        catch (Exception)
        {
            _storageDirty = true;
            _logger.LogWarning("The protected authentication cookie could not be updated.");
            if (value is null)
                throw new InvalidOperationException("The saved authentication cookie could not be removed from protected storage.");
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _gate.Dispose();

        base.Dispose(disposing);
    }
}
