using System.Net;
using gAPI.Core.Ids;
using gAPI.Core.Server.Authentication;
using gAPI.Core.Server.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace gAPI.Test.Integration;

public sealed class AuthenticationLookupCacheTests
{
    [Fact]
    public async Task RepeatedRequestsReuseRouteIdsButStillRecordEachRequest()
    {
        using var cache = new AuthenticationLookupCache<AuthUser>();
        var dbFactory = new AuthenticationTestDbContextFactory();
        var factory = new AuthenticationStateFactory<AuthUser>(dbFactory, new TestClock(), -1, -72, true, cache);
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
        Assert.Equal(first.UserIpSessionTokenRouteRequestId, second.UserIpSessionTokenRouteRequestId);
        Assert.Equal(2, second.Counter);

        var other = new AuthenticationHeaders("/test", default, IPAddress.Loopback, null, null, SessionId.New());
        var third = await factory.DoTheRest_EFCore(other, null, null, null, null, ip, default);
        Assert.NotEqual(first.SessionId, third.SessionId);
        Assert.NotEqual(first.UserIpSessionTokenRouteId, third.UserIpSessionTokenRouteId);

        await using var verify = dbFactory.CreateDbContext();
        Assert.Equal(2, await verify.UserIpSessionTokenRouteRequests.CountAsync());
        Assert.Equal(3, await verify.UserIpSessionTokenRouteRequests.SumAsync(a => a.Count));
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


    [Fact]
    public async Task BatchedRequestsKeepHoursAndRoutesSeparateAndDrainOnShutdown()
    {
        using var cache = new AuthenticationLookupCache<AuthUser>();
        var dbFactory = new AuthenticationTestDbContextFactory();
        var clock = new TestClock();
        await using var provider = new ServiceCollection()
            .AddScoped<IDbContextFactory<AuthenticationDbContext<AuthUser>>>(_ => dbFactory)
            .AddSingleton<TimeProvider>(clock)
            .AddSingleton(cache)
            .AddSingleton<Microsoft.Extensions.Logging.ILogger<AuthenticationAnalyticsQueue<AuthUser>>>(NullLogger<AuthenticationAnalyticsQueue<AuthUser>>.Instance)
            .AddSingleton<AuthenticationAnalyticsQueue<AuthUser>>()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var queue = provider.GetRequiredService<AuthenticationAnalyticsQueue<AuthUser>>();
        var factory = new AuthenticationStateFactory<AuthUser>(dbFactory, clock, -1, -72, true, cache, queue);
        var headers = new AuthenticationHeaders("/test", default, IPAddress.Loopback, null, null, SessionId.New());
        var state = await factory.CreateAuthenticationStateAsync(headers, default, recordAnalytics: false);
        await queue.StartAsync(default);
        await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => factory.RecordRequestAsync(headers, state, "/test", default, "WSS Test/Invoke").AsTask()));
        await factory.RecordRequestAsync(headers, state, "/test", default, "WSS Test/Other");
        clock.Now = clock.Now.AddHours(1);
        await factory.RecordRequestAsync(headers, state, "/test", default, "WSS Test/Invoke");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await queue.StopAsync(timeout.Token);

        await using var verify = dbFactory.CreateDbContext();
        var counts = await verify.UserIpSessionTokenRouteRequests.OrderBy(a => a.Count).Select(a => a.Count).ToListAsync();
        Assert.Equal(new[] { 1, 1, 100 }, counts);
        Assert.Equal(102, counts.Sum());
        Assert.Equal(1, await verify.Routes.CountAsync());
        Assert.Equal(2, await verify.UserIpSessionTokenRouteRequests.Select(a => a.Method).Distinct().CountAsync());
        Assert.Equal(1, await verify.Sessions.CountAsync());
    }

    [Fact]
    public async Task RelationalCounterPreservesExistingRowsAndIncrementsAtomically()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder().UseSqlite(connection).Options;
        var dbFactory = new AuthenticationTestDbContextFactory(options);
        using var cache = new AuthenticationLookupCache<AuthUser>();
        using var replicaCache = new AuthenticationLookupCache<AuthUser>();
        var clock = new TestClock();
        var factory = new AuthenticationStateFactory<AuthUser>(dbFactory, clock, -1, -72, false, cache);
        var replica = new AuthenticationStateFactory<AuthUser>(dbFactory, clock, -1, -72, false, replicaCache);
        var ip = new Ip("127.0.0.1");
        await using (var db = dbFactory.CreateDbContext())
        {
            await db.Database.EnsureCreatedAsync();
            db.Ips.Add(ip);
            await db.SaveChangesAsync();
        }

        var headers = new AuthenticationHeaders("/api/test", default, IPAddress.Loopback, null, null, SessionId.New());
        var first = await factory.DoTheRest_EFCore(headers, null, null, null, null, ip, default);
        await using (var db = dbFactory.CreateDbContext())
        {
            // Simulate two historical same-hour rows from the old writer.
            db.UserIpSessionTokenRouteRequests.Add(new UserIpSessionTokenRouteRequest(first.UserIpSessionTokenRouteId, clock.Now));
            await db.SaveChangesAsync();
        }
        var second = await replica.DoTheRest_EFCore(headers, null, null, null, null, ip, default);
        Assert.Equal(first.UserIpSessionTokenRouteRequestId, second.UserIpSessionTokenRouteRequestId);
        Assert.Equal(2, second.Counter);
        await using var verify = dbFactory.CreateDbContext();
        Assert.Equal(2, await verify.UserIpSessionTokenRouteRequests.CountAsync());
        Assert.Equal(3, await verify.UserIpSessionTokenRouteRequests.SumAsync(a => a.Count));
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 22, 12, 30, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
