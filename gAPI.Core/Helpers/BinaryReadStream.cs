namespace gAPI.Core.Helpers;

/// <summary>A forward-only, asynchronous reader over RPC byte packets.</summary>
public sealed class BinaryReadStream : Stream
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly IAsyncEnumerator<ReadOnlyMemory<byte>> _source;
    private readonly SemaphoreSlim _readGate = new(1, 1);
    private readonly object _disposeGate = new();
    private ReadOnlyMemory<byte> _remaining;
    private Task? _disposeTask;
    private bool _end;

    public BinaryReadStream(IAsyncEnumerable<ReadOnlyMemory<byte>> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source.GetAsyncEnumerator(_lifetime.Token);
    }

    public override bool CanRead => Volatile.Read(ref _disposeTask) is null;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException("Use ReadAsync for an AutoWss stream.");

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(!CanRead, this);
        await _readGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(!CanRead, this);
            if (buffer.IsEmpty || _end)
                return 0;

            using var registration = cancellationToken.UnsafeRegister(static state =>
                ((CancellationTokenSource)state!).Cancel(), _lifetime);
            while (_remaining.IsEmpty)
            {
                if (!await _source.MoveNextAsync().ConfigureAwait(false))
                {
                    _end = true;
                    cancellationToken.ThrowIfCancellationRequested();
                    return 0;
                }
                _remaining = _source.Current;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(buffer.Length, _remaining.Length);
            _remaining[..count].CopyTo(buffer);
            _remaining = _remaining[count..];
            return count;
        }
        finally
        {
            _readGate.Release();
        }
    }

    private Task BeginDispose()
    {
        lock (_disposeGate)
            return _disposeTask ??= CloseAsync();
    }

    private async Task CloseAsync()
    {
        try
        {
            await _lifetime.CancelAsync().ConfigureAwait(false);
        }
        finally
        {
            await _readGate.WaitAsync().ConfigureAwait(false);
            try
            {
                _remaining = default;
                await _source.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                _lifetime.Dispose();
                _readGate.Release();
            }
        }
    }

    private static async Task ObserveCloseAsync(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch { /* DisposeAsync reports cleanup errors; Dispose must not block a WASM thread. */ }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _ = ObserveCloseAsync(BeginDispose());
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await BeginDispose().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}
