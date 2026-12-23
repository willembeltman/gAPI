using gAPI.Example.Shared.WssPublic;
using System.Runtime.CompilerServices;

namespace gAPI.Example.WssServer;

public sealed class AnonymousOnlyApi : IAnonymousOnlyApi
{
    private static int NotificationCount;
    public void NotifyAnonymous() => Interlocked.Increment(ref NotificationCount);
    public Task SendAnonymous(CancellationToken ct) => Task.CompletedTask;
    public Task<string> ReadAnonymous(CancellationToken ct) => Task.FromResult("anonymous");
    public async IAsyncEnumerable<string> StreamAnonymous([EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        ct.ThrowIfCancellationRequested();
        yield return "anonymous";
    }

    public Task<int> GetAnonymousNotificationCount(CancellationToken ct) => Task.FromResult(Volatile.Read(ref NotificationCount));
}