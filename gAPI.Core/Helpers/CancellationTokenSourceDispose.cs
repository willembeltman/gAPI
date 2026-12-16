namespace gAPI.Core.Helpers;

public sealed class CancellationTokenSourceDispose : IDisposable
{
    private readonly CancellationTokenSource _cts;
    private readonly CancellationToken _parentToken;
    private readonly object _disposeLock = new();
    private readonly List<Action> _onDispose = [];
    private readonly List<Func<Task>> _onDisposeAsync = [];
    private int _disposed;
    private int _cancelled;

    public CancellationTokenSourceDispose(TimeSpan timeoutDuration)
        : this(timeoutDuration, null) { }

    public CancellationTokenSourceDispose(TimeSpan timeoutDuration, CancellationToken? ct = null)
    {
        _parentToken = ct.GetValueOrDefault();
        _cts = ct?.CanBeCanceled == true
            ? CancellationTokenSource.CreateLinkedTokenSource(ct.Value)
            : new CancellationTokenSource();
        Token = _cts.Token;
        TimeoutDuration = timeoutDuration;
        try { _cts.CancelAfter(timeoutDuration); }
        catch { _cts.Dispose(); throw; }
    }

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;
    public CancellationToken Token { get; }
    public bool IsCancellationRequested => Token.IsCancellationRequested;
    public TimeSpan TimeoutDuration { get; }
    public bool IsTimedOut => Token.IsCancellationRequested &&
        Volatile.Read(ref _cancelled) == 0 && !_parentToken.IsCancellationRequested;

    public void Reset() => CancelAfter(TimeoutDuration);
    public void CancelAfter(TimeSpan timeSpan) => WhileActive(() => _cts.CancelAfter(timeSpan));

    public void Register(Func<Task> action) =>
        WhileActive(() => Token.Register(() => { _ = ObserveAsync(action); }));

    public void Register(Action action) => WhileActive(() => Token.Register(() =>
    {
        try { action(); }
        catch (Exception ex) { Console.WriteLine(ex); }
    }));

    public void RegisterDispose(Action action)
    {
        lock (_disposeLock)
            if (!IsDisposed) _onDispose.Add(action);
    }

    public void RegisterDispose(Func<Task> action)
    {
        lock (_disposeLock)
            if (!IsDisposed) _onDisposeAsync.Add(action);
    }

    public async Task CancelAsync()
    {
        if (IsDisposed) return;
        Interlocked.Exchange(ref _cancelled, 1);
        try { await _cts.CancelAsync().ConfigureAwait(false); }
        catch (ObjectDisposedException) when (IsDisposed) { }
    }

    public void Cancel() => WhileActive(() =>
    {
        Interlocked.Exchange(ref _cancelled, 1);
        _cts.Cancel();
    });

    public void Dispose()
    {
        Action[] callbacks;
        Func<Task>[] asyncCallbacks;
        lock (_disposeLock)
        {
            if (IsDisposed) return;
            Volatile.Write(ref _disposed, 1);
            callbacks = [.. _onDispose];
            asyncCallbacks = [.. _onDisposeAsync];
            _onDispose.Clear();
            _onDisposeAsync.Clear();
        }

        _cts.Dispose();
        foreach (var callback in callbacks)
        {
            try { callback(); }
            catch (Exception ex) { Console.WriteLine(ex); }
        }
        foreach (var callback in asyncCallbacks)
            _ = Task.Run(() => ObserveAsync(callback));
    }

    public void ThrowIfCancellationRequested() => Token.ThrowIfCancellationRequested();

    private void WhileActive(Action action)
    {
        if (IsDisposed) return;
        try { action(); }
        catch (ObjectDisposedException) when (IsDisposed) { }
    }

    private static async Task ObserveAsync(Func<Task> callback)
    {
        try { await callback().ConfigureAwait(false); }
        catch (Exception ex) { Console.WriteLine(ex); }
    }
}
