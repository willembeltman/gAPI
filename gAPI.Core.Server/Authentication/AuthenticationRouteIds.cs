namespace gAPI.Core.Server.Authentication;

internal sealed record AuthenticationRouteIds(
    long SessionId,
    long RouteId,
    long UserIpId,
    long UserIpSessionId,
    long UserIpSessionTokenId,
    long UserIpSessionTokenRouteId);
