using gAPI.Core.Ids;
using System.Collections.Concurrent;

namespace gAPI.Core.Server.Collections;

public sealed class SessionCache
{
    private readonly TimeSpan Expiration = TimeSpan.FromMinutes(30);

    private readonly ConcurrentDictionary<SessionId, CachedSession> Sessions = new();

    public void AddOrUpdate(SessionId sessionId, string? cookieData)
    {
        Sessions[sessionId] = new CachedSession(cookieData, DateTime.UtcNow + Expiration);
    }
    // Claim a handshake once. Reading never extends or recreates it.
    public bool TryConsume(SessionId sessionId, out string? cookieData)
    {
        cookieData = null;
        if (!Sessions.TryRemove(sessionId, out var cached) || cached.ExpiresAt <= DateTime.UtcNow)
            return false;

        cookieData = cached.CookieData;
        return true;
    }

    public void Remove(SessionId sessionId)
    {
        Sessions.TryRemove(sessionId, out _);
    }

    public void Cleanup()
    {
        var now = DateTime.UtcNow;
        foreach (var kvp in Sessions)
        {
            if (kvp.Value.ExpiresAt < now)
            {
                Sessions.TryRemove(kvp);
            }
        }
    }

    private record CachedSession(string? CookieData, DateTime ExpiresAt);
}
