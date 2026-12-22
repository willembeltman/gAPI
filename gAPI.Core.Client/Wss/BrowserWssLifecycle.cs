using Microsoft.JSInterop;

namespace gAPI.Core.Client.Wss;

public static class BrowserWssLifecycle
{
    private static readonly Lock Gate = new();
    private static readonly List<WeakReference<WssClientConnection>> Connections = [];

    internal static void Register(WssClientConnection connection)
    {
        lock (Gate)
        {
            Connections.RemoveAll(item => !item.TryGetTarget(out _));
            if (!Connections.Any(item => item.TryGetTarget(out var existing) && ReferenceEquals(existing, connection)))
                Connections.Add(new(connection));
        }
    }

    internal static void Unregister(WssClientConnection connection)
    {
        lock (Gate)
            Connections.RemoveAll(item => !item.TryGetTarget(out var existing) || ReferenceEquals(existing, connection));
    }

    [JSInvokable]
    public static Task OnBrowserResumed() => Task.WhenAll(Snapshot().Select(connection => connection.BrowserResumedAsync()));

    [JSInvokable]
    public static void OnBrowserPageHidden()
    {
        foreach (var connection in Snapshot())
            connection.BrowserPageHidden();
    }

    private static WssClientConnection[] Snapshot()
    {
        lock (Gate)
        {
            Connections.RemoveAll(item => !item.TryGetTarget(out _));
            return [.. Connections.Select(item => item.TryGetTarget(out var connection) ? connection : null).OfType<WssClientConnection>()];
        }
    }
}
