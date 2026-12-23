using gAPI.Core.Server.Entities;
using gAPI.Generated;
using Microsoft.EntityFrameworkCore;
using gAPI.Test.NativeAuthentication.Shared;

namespace gAPI.Test.NativeAuthentication.Server;

public sealed class SessionApi(
    IAuthenticationService authentication,
    IDbContextFactory<AuthenticationDbContext<AuthUser>> database) : ISessionApi
{
    public Task<string> WhoAmI(CancellationToken ct)
        => Task.FromResult(authentication.UserId?.Value ?? throw new InvalidOperationException("Not authenticated."));

    public async Task ExpireToken(CancellationToken ct)
    {
        await using var db = await database.CreateDbContextAsync(ct);
        var tokenId = authentication.AuthenticationState.Token?.Id ?? throw new InvalidOperationException("No token.");
        var token = await db.Tokens.SingleAsync(t => t.Id == tokenId, ct);
        token.Date = DateTimeOffset.UtcNow.AddDays(-30);
        await db.SaveChangesAsync(ct);
    }
}
