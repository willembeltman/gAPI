namespace gAPI.Core.Client.Interfaces;

/// <summary>Opt-in protected storage for the native authentication cookie, scoped by endpoint.</summary>
public interface IAuthenticationCookieStore
{
    Task<string?> GetAsync(string key);
    Task SetAsync(string key, string value);
    Task RemoveAsync(string key);
}
