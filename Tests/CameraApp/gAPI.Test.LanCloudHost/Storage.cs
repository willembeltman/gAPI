using gAPI.Core.Ids;
using gAPI.Core.Server.Interfaces;
using gAPI.Test.CameraContracts;
namespace gAPI.Test.CameraBus;
public sealed class StorageState
{
    public int Count => Volatile.Read(ref count);
    public int count;
    public TaskCompletionSource ReleaseSecondWrite { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}
public sealed class CameraStorageBus(StorageState state, IConfiguration configuration) : ICameraStorageBus, IHostedBusService
{
    public Task OnStartedAsync(ServiceId id, CancellationToken ct) => Task.CompletedTask;
    public Task OnStoppedAsync(ServiceId id, CancellationToken ct) => Task.CompletedTask;
    public Task OnSubscribedAsync(ServiceId id, ServiceSubscriptionId subscription, CancellationToken ct) => Task.CompletedTask;
    public Task OnUnsubscribedAsync(ServiceId id, ServiceSubscriptionId subscription, CancellationToken ct) => Task.CompletedTask;
    public Task Ping(CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    public async Task Write_ReadOnlyMemory(string path, long offset, ReadOnlyMemory<byte> chunk, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (path != "dummy.mp4" || offset != state.Count || chunk.IsEmpty) throw new InvalidOperationException("Invalid chunk.");
        Interlocked.Increment(ref state.count);
        if (offset == 1 && configuration.GetValue<bool>("CameraHoldSecondWrite"))
            await state.ReleaseSecondWrite.Task.WaitAsync(ct);
    }
}