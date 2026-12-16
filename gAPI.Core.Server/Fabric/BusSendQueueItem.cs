namespace gAPI.Core.Server.Fabric;

// The caller retains ownership of serialized buffers until Sent completes.
// A queued item may be cancelled; a writer that started must release it first.
internal sealed class BusSendQueueItem(Action<BinaryWriter> write, TaskCompletionSource? sent)
{
    private int _state;
    public Action<BinaryWriter> Write { get; } = write;
    public TaskCompletionSource? Sent { get; } = sent;

    public bool TryBeginWrite() => Interlocked.CompareExchange(ref _state, 1, 0) == 0;

    public void CancelBeforeWrite(CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _state, 2, 0) == 0)
            Sent?.TrySetCanceled(ct);
    }

    public void FailBeforeWrite(Exception error)
    {
        if (Interlocked.CompareExchange(ref _state, 2, 0) == 0)
            Sent?.TrySetException(error);
    }
}
