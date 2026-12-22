using gAPI.Core.Server.Entities;
using Microsoft.Extensions.Caching.Memory;

namespace gAPI.Core.Server.Authentication;

// One bounded cache per authentication database/service provider.
public sealed class AuthenticationLookupCache<TUser>(int tokenCacheSeconds = 0) : IDisposable
    where TUser : AuthUser
{
    private readonly MemoryCache Tokens = new(new MemoryCacheOptions { SizeLimit = 8192 });
    private readonly MemoryCache Routes = new(new MemoryCacheOptions { SizeLimit = 16384 });
    private readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private readonly int TokenCacheSeconds = Math.Clamp(tokenCacheSeconds, 0, 30);

    internal async Task<UserToken?> GetTokenAsync(string hash, DateTimeOffset shortAgo, DateTimeOffset longAgo, Func<Task<UserToken?>> read, CancellationToken ct)
    {
        if (TokenCacheSeconds == 0)
            return await read();

        if (Tokens.TryGetValue<TokenSnapshot>(hash, out var cached) && cached!.Date > shortAgo && cached.Date > longAgo)
            return cached.ToEntity();

        var gate = GetGate(hash.GetHashCode());
        await gate.WaitAsync(ct);
        try
        {
            if (Tokens.TryGetValue<TokenSnapshot>(hash, out cached) && cached!.Date > shortAgo && cached.Date > longAgo)
                return cached.ToEntity();

            var token = await read();
            if (token != null && token.Date > shortAgo && token.Date > longAgo)
                Tokens.Set(hash, new TokenSnapshot(token.Id, token.UserId, token.TokenHash, token.Date),
                    new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(TokenCacheSeconds) });
            return token;
        }
        finally
        {
            gate.Release();
        }
    }

    internal async Task<AuthenticationRouteIds> GetRouteAsync(AuthenticationRouteKey key, Func<Task<AuthenticationRouteIds>> resolve, CancellationToken ct)
    {
        if (Routes.TryGetValue<AuthenticationRouteIds>(key, out var cached))
            return cached!;

        var gate = GetGate(key.GetHashCode());
        await gate.WaitAsync(ct);
        try
        {
            if (Routes.TryGetValue<AuthenticationRouteIds>(key, out cached))
                return cached!;

            var ids = await resolve();
            Routes.Set(key, ids, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) });
            return ids;
        }
        finally
        {
            gate.Release();
        }
    }

    internal void RemoveRoute(AuthenticationRouteKey key) => Routes.Remove(key);

    private SemaphoreSlim GetGate(int hash) => Gates[(int)((uint)hash % (uint)Gates.Length)];

    public void Dispose()
    {
        Tokens.Dispose();
        Routes.Dispose();
        foreach (var gate in Gates)
            gate.Dispose();
    }

    private sealed record TokenSnapshot(long Id, Guid UserId, string Hash, DateTimeOffset Date)
    {
        public UserToken ToEntity() => new() { Id = Id, UserId = UserId, TokenHash = Hash, Date = Date };
    }
}
