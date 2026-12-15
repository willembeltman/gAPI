namespace gAPI.Core.Helpers;

/// <summary>Registers asynchronous stream cleanup once without running it as async void.</summary>
public sealed class StreamCancellationCleanup(CancellationToken token)
{
    private int _registered;

    public void Register(Func<Task> cleanup, Action<Exception> onError)
    {
        if (Interlocked.Exchange(ref _registered, 1) != 0)
            return;

        token.Register(() => { _ = ObserveAsync(cleanup, onError); });
    }

    private static async Task ObserveAsync(Func<Task> cleanup, Action<Exception> onError)
    {
        try { await cleanup().ConfigureAwait(false); }
        catch (Exception ex) { onError(ex); }
    }
}
