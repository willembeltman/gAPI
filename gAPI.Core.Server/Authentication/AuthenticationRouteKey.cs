namespace gAPI.Core.Server.Authentication;

internal readonly record struct AuthenticationRouteKey(
    string SessionId,
    string Route,
    Guid? UserId,
    long? TokenId,
    long IpId);
