using gAPI.Core.Server.Authentication;
using gAPI.Core.Server.Entities;

namespace gAPI.Core.Server.Interfaces;

public interface IAuthenticationStateFactory<TUser>
    where TUser : AuthUser
{
    Task<AuthenticationState<TUser>> CreateAuthenticationStateAsync(AuthenticationHeaders headers, CancellationToken ct);
    Task<AuthenticationState<TUser>> CreateAuthenticationStateAsync(AuthenticationHeaders headers, CancellationToken ct, bool recordAnalytics)
        => CreateAuthenticationStateAsync(headers, ct);
    ValueTask RecordRequestAsync(AuthenticationHeaders headers, AuthenticationState<TUser> state, string path, CancellationToken ct, string? method = null)
        => ValueTask.CompletedTask;
}