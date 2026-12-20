using gAPI.Generated;
using gAPI.Test.CameraContracts;

namespace gAPI.Test.CameraApi;

public sealed class CameraApi(IClientContext clients, IAuthenticationService auth, IBusContext bus, ProbeState state) : ICameraApi
{
    public async Task StartFeed(CancellationToken ct)
    {
        // As in Ha, wait for the storage route, then consume the session-targeted
        // hub stream with a 600-second timeout and forward each chunk to storage.
        while (true)
        {
            try { await bus.CameraStorageBus.ToAny(TimeSpan.FromSeconds(2)).Ping(ct); break; }
            catch (gAPI.Core.Helpers.RemoteException) { await Task.Delay(100, ct); }
        }
        var hub = clients.CameraHub.ToSession(auth.SessionId, TimeSpan.FromSeconds(600));
        state.Start(() => ConsumeAsync(hub.GetCameraFeed));
    }

    private async Task ConsumeAsync(Func<CancellationToken, IAsyncEnumerable<ReadOnlyMemory<byte>>> getFeed)
    {
        // Registration returns; the source feed owns an independent API-side lifetime.
        using var runCts = new CancellationTokenSource();
        var runToken = runCts.Token;
        var frames = 0;
        var waitingForFrame = true;
        var exceptionFromMoveNext = false;
        try
        {
            await using var feed = getFeed(runToken).GetAsyncEnumerator(runToken);
            while (true)
            {
                var move = feed.MoveNextAsync();
                state.MoveNextPending = !move.IsCompleted;
                bool hasFrame;
                try { hasFrame = await move.ConfigureAwait(false); }
                catch { exceptionFromMoveNext = true; throw; }
                finally { state.MoveNextPending = false; }
                if (!hasFrame) break;
                waitingForFrame = false;
                await bus.CameraStorageBus.ToAny().Write_ReadOnlyMemory("dummy.mp4", frames, feed.Current, runToken);
                frames++;
                waitingForFrame = true;
            }
            state.Finish(new { outcome = "graceful", frames, at = DateTimeOffset.UtcNow });
        }
        catch (Exception ex)
        {
            state.Finish(new { outcome = "exception", frames, at = DateTimeOffset.UtcNow, runCanceled = runToken.IsCancellationRequested, waitingForFrame, exceptionFromMoveNext, error = ex.GetType().FullName, message = ex.Message });

        }
    }
}