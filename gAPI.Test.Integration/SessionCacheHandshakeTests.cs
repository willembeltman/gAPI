using gAPI.Core.Ids;
using gAPI.Core.Server.Collections;
using Xunit;

namespace gAPI.Test.Integration;

public sealed class SessionCacheHandshakeTests
{
    [Fact]
    public async Task PendingHandshakeCanOnlyBeConsumedOnce()
    {
        var cache = new SessionCache();
        var id = SessionId.New();
        cache.AddOrUpdate(id, "synthetic-cookie");

        var results = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() =>
            cache.TryConsume(id, out var value) ? value : null)));

        Assert.Equal("synthetic-cookie", Assert.Single(results.OfType<string>()));
        Assert.False(cache.TryConsume(id, out _));
    }

    [Fact]
    public void FreshHttpHandshakeCanRearmSameSession()
    {
        var cache = new SessionCache();
        var id = SessionId.New();

        cache.AddOrUpdate(id, "initial");
        Assert.True(cache.TryConsume(id, out var first));
        Assert.Equal("initial", first);
        Assert.False(cache.TryConsume(id, out _));

        cache.AddOrUpdate(id, "fresh");
        Assert.True(cache.TryConsume(id, out var second));
        Assert.Equal("fresh", second);
        Assert.False(cache.TryConsume(id, out _));
    }
}
