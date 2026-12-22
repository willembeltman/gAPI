using gAPI.Core.Ids;
using gAPI.Core.Server.Authentication;
using Microsoft.AspNetCore.Http;
using System.Net;
using System.Security.Claims;

namespace gAPI.Core.Server.Interfaces;

public interface IServerAuthenticationService
{
    UserId? UserId { get; }
    SessionId SessionId { get; }
    bool Initialized { get; }
    AuthenticationInitializeResult Result { get; }
    AuthenticationHeaders Headers { get; }

    Task<AuthenticationInitializeResult> InitializeAsync(
        PathString path,
        QueryString query,
        IPAddress? ipAddress,
        string? cookieData,
        string? sessionData,
        string? stateData,
        CancellationToken ct);

    Task<AuthenticationInitializeResult> InitializeAsync(PathString path, QueryString query, IPAddress? ipAddress, string? cookieData, string? sessionData, string? stateData, CancellationToken ct, string? analyticsPath, string? analyticsMethod)
        => InitializeAsync(path, query, ipAddress, cookieData, sessionData, stateData, ct);

    ValueTask RecordRequestAsync(string path, CancellationToken ct, string? method = null) => ValueTask.CompletedTask;

    bool IsStateDataChanged();
    string? GetStateData();
    Task<AuthenticationInitializeResult> UpdateStateDataAsync(string? stateData, CancellationToken ct);

    bool IsCookieDataChanged();
    string? GetCookieData();

    Task<bool> AuthenticateUserAsync(string userId, CancellationToken ct);
    Task<bool> LogoffAsync(CancellationToken ct);
    Task<ClaimsPrincipal> GetClaimsPrincipalAsync(CancellationToken ct);
}
