namespace gAPI.Core.Server.Fabric;

// The caller retains ownership of serialized buffers until Sent completes.
// A queued item may be cancelled; a writer that started must release it first.
internal sealed class BusSendQueueItem(Action<BinaryWriter> write, TaskCompletionSource? sent)
{
    private enum WriteState { Queued, Writing, Skipped }

    private int _state = (int)WriteState.Queued;
    public Action<BinaryWriter> Write { get; } = write;
    public TaskCompletionSource? Sent { get; } = sent;

    public bool TryBeginWrite() => Interlocked.CompareExchange(ref _state, (int)WriteState.Writing, (int)WriteState.Queued) == (int)WriteState.Queued;

    public void CancelBeforeWrite(CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _state, (int)WriteState.Skipped, (int)WriteState.Queued) == (int)WriteState.Queued)
            Sent?.TrySetCanceled(ct);
    }

    public void FailBeforeWrite(Exception error)
    {
        if (Interlocked.CompareExchange(ref _state, (int)WriteState.Skipped, (int)WriteState.Queued) == (int)WriteState.Queued)
            Sent?.TrySetException(error);
    }
}
