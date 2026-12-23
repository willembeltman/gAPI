using gAPI.Core.Attributes;

namespace gAPI.Example.Shared.WssPublic;

[GenerateApi]
public interface IAnonymousOnlyApi
{
    [IsNotAuthorized]
    void NotifyAnonymous();
    [IsNotAuthorized]
    Task SendAnonymous(CancellationToken ct);
    [IsNotAuthorized]
    Task<string> ReadAnonymous(CancellationToken ct);
    [IsNotAuthorized]
    IAsyncEnumerable<string> StreamAnonymous(CancellationToken ct);
    Task<int> GetAnonymousNotificationCount(CancellationToken ct);
}