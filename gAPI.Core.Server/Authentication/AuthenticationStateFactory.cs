using gAPI.Core.Server.Entities;
using gAPI.Core.Server.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace gAPI.Core.Server.Authentication;

public class AuthenticationStateFactory<TUser>(
    IDbContextFactory<AuthenticationDbContext<TUser>> dbFactory,
    TimeProvider dateTime,
    double ShortHoursAgo,
    double LongHoursAgo,
#pragma warning disable CS9113 // Parameter is unread.
    bool UseMemoryDatabase,
    AuthenticationLookupCache<TUser>? cache = null,
    AuthenticationAnalyticsQueue<TUser>? analytics = null)
#pragma warning restore CS9113 // Parameter is unread.
    : IAuthenticationStateFactory<TUser>
    where TUser : AuthUser
{
    private static readonly SemaphoreSlim[] CounterGates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public Task<AuthenticationState<TUser>> CreateAuthenticationStateAsync(AuthenticationHeaders headers, CancellationToken ct)
        => CreateAuthenticationStateAsync(headers, ct, true);

    public async Task<AuthenticationState<TUser>> CreateAuthenticationStateAsync(
        AuthenticationHeaders headers,
        CancellationToken ct,
        bool recordAnalytics)
    {
        using var db = await dbFactory.CreateDbContextAsync(ct);
        var shortago = dateTime.GetUtcNow().AddHours(ShortHoursAgo);
        var longago = dateTime.GetUtcNow().AddHours(LongHoursAgo);

        UserToken? dbToken = null;
        TUser? dbUser = null;

        if (headers.CookieHash != null)
        {
            var hash = headers.CookieHash;
            async Task<UserToken?> ReadToken() => await db.Tokens
                .AsNoTracking()
                .OrderByDescending(a => a.Date)
                .FirstOrDefaultAsync(a => a.TokenHash == hash && a.Date > longago, ct);
            dbToken = cache == null
                ? await ReadToken()
                : await cache.GetTokenAsync(hash, shortago, longago, ReadToken, ct);
        }

        if (dbToken != null &&
            dbToken.Date > longago)
        {
            dbUser = await db.Users
                .FirstOrDefaultAsync(a =>
                    a.Id == dbToken.UserId,
                    ct);
            if (dbUser != null)
            {
                if (dbToken.Date < shortago)
                {
                    var cookieHash = headers.CreateNewCookie();
                    dbToken = new UserToken(dbUser.Id, cookieHash);
                    await db.Tokens.AddAsync(dbToken, ct);
                    await db.SaveChangesAsync(ct);
                }
            }
        }

        var dbIp = await db.Ips
            .FirstOrDefaultAsync(a =>
                a.Address == headers.IpAdress.ToString(),
                ct);
        if (dbIp == null)
        {
            dbIp = new Ip(headers.IpAdress.ToString());
            await db.Ips.AddAsync(dbIp, ct);
            await db.SaveChangesAsync(ct);
        }

        var authState = new AuthenticationState<TUser>(
            dbUser,
            dbToken,
            dbIp);

        if (recordAnalytics)
            await RecordRequestAsync(headers, authState, headers.AnalyticsPath ?? headers.Path.Value ?? "/", ct, headers.AnalyticsMethod);

        return authState;
    }

    public async ValueTask RecordRequestAsync(AuthenticationHeaders headers, AuthenticationState<TUser> state, string path, CancellationToken ct, string? method = null)
    {
        path = AnalyticsRequestMetadata.NormalizePath(path);
        method = AnalyticsRequestMetadata.NormalizeMethod(method);
        var key = new AuthenticationRouteKey(headers.SessionId.Value, System.Net.WebUtility.UrlEncode(path), state.User?.Id, state.Token?.Id, state.Ip.Id);
        var now = dateTime.GetUtcNow();
        if (analytics != null)
            await analytics.EnqueueAsync(key, now, ct, method);
        else
            await RecordBatchAsync(key, now, 1, ct, method);
    }

    public async Task<RequestIds?> DoTheRest(
        AuthenticationHeaders headers,
        Guid? userId, long? authenticationTokenId,
        TUser? dbUser, UserToken? dbToken, Ip dbIp,
        CancellationToken ct)
    {
        try
        {
            return await DoTheRest_EFCore(headers, userId, authenticationTokenId, dbUser, dbToken, dbIp, ct);
        }
        catch 
        {

        }
        return null;
    }

    public async Task<RequestIds> DoTheRest_EFCore(
        AuthenticationHeaders headers,
        Guid? userId, long? authenticationTokenId,
        TUser? dbUser, UserToken? dbToken, Ip dbIp,
        CancellationToken ct)
    {
        var key = new AuthenticationRouteKey(headers.SessionId.Value, headers.EncodedPath, userId, authenticationTokenId, dbIp.Id);
        return await RecordBatchAsync(key, dateTime.GetUtcNow(), 1, ct);
    }

    internal async Task<RequestIds> RecordBatchAsync(AuthenticationRouteKey key, DateTimeOffset date, int count, CancellationToken ct, string? method = null)
    {
        if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
        var ids = cache == null
            ? await ResolveRouteAsync(key, ct)
            : await cache.GetRouteAsync(key, () => ResolveRouteAsync(key, ct), ct);

        date = date.ToUniversalTime();
        var gate = CounterGates[(int)((uint)HashCode.Combine(ids.UserIpSessionTokenRouteId, date.Year, date.DayOfYear, date.Hour) % (uint)CounterGates.Length)];
        await gate.WaitAsync(ct);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var candidate = new UserIpSessionTokenRouteRequest(ids.UserIpSessionTokenRouteId, date) { Count = count, Method = method ?? string.Empty };
            var bucket = db.UserIpSessionTokenRouteRequests.Where(a =>
                a.UserIpSessionTokenRouteId == candidate.UserIpSessionTokenRouteId &&
                a.Year == candidate.Year && a.Month == candidate.Month && a.Day == candidate.Day && a.Hour == candidate.Hour && a.Method == candidate.Method);
            var request = await bucket.OrderBy(a => a.Id).FirstOrDefaultAsync(ct);
            if (request == null)
            {
                request = candidate;
                db.UserIpSessionTokenRouteRequests.Add(request);
                await db.SaveChangesAsync(ct);
            }
            else if (db.Database.IsInMemory())
            {
                request.Count = checked(request.Count + count);
                await db.SaveChangesAsync(ct);
            }
            else
            {
                // Atomic increment: replicas cannot overwrite each other's counts.
                // Legacy duplicate hour rows remain intact; totals are summed across the bucket.
                var id = request.Id;
                var updated = await db.UserIpSessionTokenRouteRequests.Where(a => a.Id == id)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(a => a.Count, a => a.Count + count), ct);
                if (updated != 1) throw new DbUpdateException("Analytics bucket was removed while recording.");
                request.Count = await db.UserIpSessionTokenRouteRequests.Where(a => a.Id == id).Select(a => a.Count).SingleAsync(ct);
            }
            return new RequestIds
            {
                Counter = request.Count,
                RouteId = ids.RouteId,
                SessionId = ids.SessionId,
                UserIpId = ids.UserIpId,
                UserIpSessionId = ids.UserIpSessionId,
                UserIpSessionTokenId = ids.UserIpSessionTokenId,
                UserIpSessionTokenRouteId = ids.UserIpSessionTokenRouteId,
                UserIpSessionTokenRouteRequestId = request.Id
            };
        }
        catch (DbUpdateException)
        {
            cache?.RemoveRoute(key);
            throw;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<AuthenticationRouteIds> ResolveRouteAsync(AuthenticationRouteKey key, CancellationToken ct)
    {
        using var db = await dbFactory.CreateDbContextAsync(ct);
        var dbSession = await db.Sessions
            .FirstOrDefaultAsync(a =>
                a.SessionId == key.SessionId,
                ct);
        if (dbSession == null)
        {
            dbSession = new Session(key.SessionId);
            await db.Sessions.AddAsync(dbSession, ct);
            await db.SaveChangesAsync(ct);
        }

        var dbRoute = await db.Routes
            .FirstOrDefaultAsync(a =>
                a.RouteName == key.Route,
                ct);
        if (dbRoute == null)
        {
            dbRoute = new Route(key.Route);
            await db.Routes.AddAsync(dbRoute, ct);
            await db.SaveChangesAsync(ct);
        }

        var dbUserIp = await db.UserIps
            .FirstOrDefaultAsync(a =>
                a.UserId == key.UserId &&
                a.IpId == key.IpId,
                ct);
        if (dbUserIp == null)
        {
            dbUserIp = new UserIp(key.UserId, key.IpId);
            await db.UserIps.AddAsync(dbUserIp, ct);
            await db.SaveChangesAsync(ct);
        }

        var dbUserIpSession = await db.UserIpSessions
                .FirstOrDefaultAsync(a =>
                    a.UserIpId == dbUserIp.Id &&
                    a.SessionId == dbSession.Id,
                    ct);
        if (dbUserIpSession == null)
        {
            dbUserIpSession = new UserIpSession(dbUserIp, dbSession);
            await db.UserIpSessions.AddAsync(dbUserIpSession, ct);
            await db.SaveChangesAsync(ct);
        }

        var dbUserIpSessionToken = await db.UserIpSessionTokens
            .FirstOrDefaultAsync(a =>
                a.TokenId == key.TokenId &&
                a.UserIpSessionId == dbUserIpSession.Id,
                ct);
        if (dbUserIpSessionToken == null)
        {
            dbUserIpSessionToken = new UserIpSessionToken { UserIpSessionId = dbUserIpSession.Id, TokenId = key.TokenId };
            await db.UserIpSessionTokens.AddAsync(dbUserIpSessionToken, ct);
            await db.SaveChangesAsync(ct);
        }

        var dbUserIpSessionTokenRoute = await db.UserIpSessionTokenRoutes
            .FirstOrDefaultAsync(a =>
                a.RouteId == dbRoute.Id &&
                a.UserIpSessionTokenId == dbUserIpSessionToken.Id,
                ct);
        if (dbUserIpSessionTokenRoute == null)
        {
            dbUserIpSessionTokenRoute = new UserIpSessionTokenRoute(dbUserIpSessionToken, dbRoute);
            await db.UserIpSessionTokenRoutes.AddAsync(dbUserIpSessionTokenRoute, ct);
            await db.SaveChangesAsync(ct);
        }

        return new AuthenticationRouteIds(
            dbSession.Id, dbRoute.Id, dbUserIp.Id, dbUserIpSession.Id,
            dbUserIpSessionToken.Id, dbUserIpSessionTokenRoute.Id);
    }
}
