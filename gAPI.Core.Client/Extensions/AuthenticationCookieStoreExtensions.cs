using System.Net.Http;
using gAPI.Core.Client.Config;
using gAPI.Core.Client.Http;
using gAPI.Core.Client.Interfaces;
using gAPI.Core.Client.Razor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace gAPI.Core.Client.Extensions;

public static class AuthenticationCookieStoreExtensions
{
    private static Func<IAuthenticationCookieStore>? _platformStoreFactory;

    /// <summary>Called by the generated native app bootstrap. No MAUI dependency is required here.</summary>
    public static void SetPlatformAuthenticationCookieStore(
        Func<string, Task<string?>> get,
        Func<string, string, Task> set,
        Func<string, bool> remove)
    {
        _platformStoreFactory = () => new DelegateStore(get, set, remove);
    }

    /// <summary>Register protected storage, for example MAUI SecureStorage.Default.</summary>
    public static IServiceCollection AddAuthenticationCookieStore(
        this IServiceCollection services,
        Func<string, Task<string?>> get,
        Func<string, string, Task> set,
        Func<string, bool> remove)
    {
        services.AddSingleton<IAuthenticationCookieStore>(new DelegateStore(get, set, remove));
        return services;
    }

    public static IHttpClientBuilder AddAuthenticationCookies(this IHttpClientBuilder builder, ClientConfig config)
    {
        var name = builder.Name;
        if (!OperatingSystem.IsBrowser() && _platformStoreFactory is { } factory)
            builder.Services.TryAddSingleton<IAuthenticationCookieStore>(_ => factory());

        // Preserve the framework's default browser and non-persistent handlers.
        builder.ConfigurePrimaryHttpMessageHandler((handler, sp) =>
        {
            if (OperatingSystem.IsBrowser() || sp.GetService<IAuthenticationCookieStore>() is null)
                return;

            // Cookies and redirects must be under the same handler's control:
            // a manually attached cookie must not follow a cross-origin redirect.
            switch (handler)
            {
                case HttpClientHandler http:
                    http.UseCookies = false;
                    http.AllowAutoRedirect = false;
                    break;
                case SocketsHttpHandler sockets:
                    sockets.UseCookies = false;
                    sockets.AllowAutoRedirect = false;
                    break;
                default:
                    throw new InvalidOperationException("Protected authentication cookie storage requires the standard native HTTP handler.");
            }
        });

        builder.AddHttpMessageHandler(sp =>
        {
            if (!OperatingSystem.IsBrowser() && sp.GetService<IAuthenticationCookieStore>() is { } store)
                return new PersistentAuthenticationCookieHandler(
                    new Uri(config.ApiBackendUrl), name, store,
                    sp.GetRequiredService<ILogger<PersistentAuthenticationCookieHandler>>());

            return new WithCookiesHandler();
        });

        // In particular, never put Cookie/Set-Cookie or session IDs into HTTP logs.
        builder.RedactLoggedHeaders(_ => true);
        return builder;
    }

    private sealed class DelegateStore(
        Func<string, Task<string?>> get,
        Func<string, string, Task> set,
        Func<string, bool> remove) : IAuthenticationCookieStore
    {
        public Task<string?> GetAsync(string key) => get(key);
        public Task SetAsync(string key, string value) => set(key, value);
        public Task RemoveAsync(string key)
        {
            remove(key);
            return Task.CompletedTask;
        }
    }
}
