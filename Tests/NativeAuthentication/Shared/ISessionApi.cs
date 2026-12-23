using gAPI.Core.Attributes;

namespace gAPI.Test.NativeAuthentication.Shared;

[GenerateApi]
[IsAuthorized]
public interface ISessionApi
{
    Task<string> WhoAmI(CancellationToken ct);
    Task ExpireToken(CancellationToken ct);
}
