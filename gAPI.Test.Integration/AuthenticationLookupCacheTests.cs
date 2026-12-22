using System.Net;
using gAPI.Core.Ids;
using gAPI.Core.Server.Authentication;
using gAPI.Core.Server.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace gAPI.Test.Integration;

public sealed class AuthenticationLookupCacheTests
{
    [Fact]
    public async Task RepeatedRequestsReuseRouteIdsButStillRecordEachRequest()
    {
        using var cache = new AuthenticationLookupCache<AuthUser>();
        var dbFactory = new AuthenticationTestDbContextFactory();
        var factory = new AuthenticationStateFactory<AuthUser>(dbFactory, TimeProvider.System, -1, -72, true, cache);
        var ip = new Ip("127.0.0.1");
        await using (var db = dbFactory.CreateDbContext())
        {
            db.Ips.Add(ip);
            await db.SaveChangesAsync();
        }

        var headers = new AuthenticationHeaders("/test", default, IPAddress.Loopback, null, null, SessionId.New());
        var first = await factory.DoTheRest_EFCore(headers, null, null, null, null, ip, default);
        var lookupCount = dbFactory.LookupCount;
        Assert.True(lookupCount >= 6);
        var count = dbFactory.ContextCount;
        var second = await factory.DoTheRest_EFCore(headers, null, null, null, null, ip, default);
        Assert.Equal(count + 1, dbFactory.ContextCount);
        Assert.Equal(lookupCount, dbFactory.LookupCount);
        Assert.Equal(first.UserIpSessionTokenRouteId, second.UserIpSessionTokenRouteId);
        Assert.NotEqual(first.UserIpSessionTokenRouteRequestId, second.UserIpSessionTokenRouteRequestId);

        var other = new AuthenticationHeaders("/test", default, IPAddress.Loopback, null, null, SessionId.New());
        var third = await factory.DoTheRest_EFCore(other, null, null, null, null, ip, default);
        Assert.NotEqual(first.SessionId, third.SessionId);
        Assert.NotEqual(first.UserIpSessionTokenRouteId, third.UserIpSessionTokenRouteId);

        await using var verify = dbFactory.CreateDbContext();
        Assert.Equal(3, await verify.UserIpSessionTokenRouteRequests.CountAsync());
        Assert.Equal(2, await verify.UserIpSessionTokenRoutes.CountAsync());
    }

    [Fact]
    public async Task TokenCachingNeverCachesUserLockoutOrAcceptsDifferentCredentials()
    {
        using var cache = new AuthenticationLookupCache<AuthUser>(30);
        var dbFactory = new AuthenticationTestDbContextFactory();
        var factory = new AuthenticationStateFactory<AuthUser>(dbFactory, TimeProvider.System, -1, -72, true, cache);
        var headers = new AuthenticationHeaders("/test", default, IPAddress.Loopback, "synthetic-cookie", null, SessionId.New());
        var user = new AuthUser { Email = "test@example.test", UserName = "test", PasswordHash = "not-a-real-password" };
        await using (var db = dbFactory.CreateDbContext())
        {
            db.Users.Add(user);
            db.Ips.Add(new Ip("127.0.0.1"));
            db.Tokens.Add(new UserToken(user.Id, headers.CookieHash!));
            await db.SaveChangesAsync();
        }

        var first = await factory.CreateAuthenticationStateAsync(headers, default);
        Assert.Equal(user.Id, first.User!.Id);
        Assert.False(first.User.LockedOut);
        var tokenLookups = dbFactory.TokenLookupCount;

        await using (var db = dbFactory.CreateDbContext())
        {
            var stored = await db.Users.SingleAsync();
            stored.LockedOut = true;
            await db.SaveChangesAsync();
        }

        var second = await factory.CreateAuthenticationStateAsync(headers, default);
        Assert.True(second.User!.LockedOut);
        Assert.Equal(tokenLookups, dbFactory.TokenLookupCount);
        var invalid = new AuthenticationHeaders("/test", default, IPAddress.Loopback, "other-cookie", null, headers.SessionId);
        Assert.Null((await factory.CreateAuthenticationStateAsync(invalid, default)).User);
        Assert.True(dbFactory.TokenLookupCount > tokenLookups);
    }

}
