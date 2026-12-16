namespace gAPI.Core.Helpers;

/// <summary>A frame borrowing caller-owned data until the writer has finished reading it.</summary>
internal sealed class QueuedWrite<TWrite>(TWrite write, TaskCompletionSource? completion)
{
    private enum State { Queued, Writing, Skipped }

    private int state = (int)State.Queued;
    public TWrite Write { get; } = write;
    public TaskCompletionSource? Sent { get; } = completion;

    public bool TryBeginWrite() =>
        Interlocked.CompareExchange(ref state, (int)State.Writing, (int)State.Queued) == (int)State.Queued;

    public CancellationTokenRegistration RegisterCancellation(CancellationToken ct) =>
        ct.UnsafeRegister(static (item, token) => ((QueuedWrite<TWrite>)item!).CancelBeforeWrite(token), this);

    private void CancelBeforeWrite(CancellationToken ct)
    {
        if (TrySkip())
            Sent?.TrySetCanceled(ct);
    }

    public void FailBeforeWrite(Exception error)
    {
        if (TrySkip())
            Sent?.TrySetException(error);
    }

    private bool TrySkip() =>
        Interlocked.CompareExchange(ref state, (int)State.Skipped, (int)State.Queued) == (int)State.Queued;
}