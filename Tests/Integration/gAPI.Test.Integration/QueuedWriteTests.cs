using gAPI.Core.Helpers;
using Xunit;

namespace gAPI.Test.Integration;

public sealed class QueuedWriteTests
{
    [Fact]
    public async Task CancellationWhileQueued_PreventsReadingThePayload()
    {
        using var cts = new CancellationTokenSource();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var write = new QueuedWrite<Action>(() => throw new InvalidOperationException("Unexpected write."), completion);
        using var registration = write.RegisterCancellation(cts.Token);

        cts.Cancel();

        Assert.False(write.TryBeginWrite());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => completion.Task);
    }

    [Fact]
    public void CancellationWhileWriting_DoesNotReleaseTheBorrowedPayload()
    {
        using var cts = new CancellationTokenSource();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var write = new QueuedWrite<Action>(() => { }, completion);
        using var registration = write.RegisterCancellation(cts.Token);

        Assert.True(write.TryBeginWrite());
        cts.Cancel();

        Assert.False(completion.Task.IsCompleted);
        Assert.True(write.Sent!.TrySetResult());
        Assert.True(completion.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task DisconnectWhileQueued_FailsTheWaiterAndSkipsTheFrame()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var write = new QueuedWrite<Action>(() => { }, completion);
        var error = new IOException("Local test transport stopped.");

        write.FailBeforeWrite(error);

        Assert.False(write.TryBeginWrite());
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => completion.Task));
    }
}
