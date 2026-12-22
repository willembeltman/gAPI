using Microsoft.Extensions.Hosting;
using System.Diagnostics;

namespace gAPI.Core.Server.Dashboard;

/// <summary>
/// Terminal-specific presentation and input. The runtime exposes snapshots instead of UI objects.
/// </summary>
public sealed class DashboardConsoleOutput : IHostedService
{
    private readonly ScrollWindow LogWindow = new("Console", new(2, 1), new(116, 12));
    private readonly ScrollWindow ConnectionsWindow = new("Connections", new(2, 14), new(30, 15));
    private readonly ScrollWindow SubscriptionsWindow = new("Subscriptions", new(34, 14), new(84, 15));

    public IDashboardName Config { get; }
    public ApplicationNameGetter NameGetter { get; }

    private readonly ConsoleBuffer ConsoleBuffer;
    private readonly IDashboardSnapshotGetter Manager;

    private bool Dirty = true;
    private long LastTrafficAlert;
    private CancellationTokenSource? Cts;
    private Task? Worker;

    public DashboardConsoleOutput(
        IDashboardName config,
        ApplicationNameGetter nameGetter,
        ConsoleBuffer consoleBuffer,
        IDashboardSnapshotGetter manager)
    {
        Config = config;
        NameGetter = nameGetter;
        ConsoleBuffer = consoleBuffer;
        Manager = manager;
        LogWindow.SetItems(
        [
            new ColorLine { Text = "Server started!" },
            new ColorLine { Text = "" },
            new ColorLine { Text = "press q to exit..." },
            new ColorLine { Text = "press r to restart all connections..." },
            new ColorLine { Text = "" },
            new ColorLine { Text = $"Listening to {Config.DashboardName}" },
        ]);
    }

    public async Task StartAsync(CancellationToken ct2)
    {
        if (CanRenderConsole() == false)
            return;

        Cts = CancellationTokenSource.CreateLinkedTokenSource(ct2);
        var ct = Cts.Token;

        Worker = Task.Run(async () =>
        {
            var screen = new Screen([LogWindow, ConnectionsWindow, SubscriptionsWindow]);
            var width = 0;
            var height = 0;
            var stopwatch = Stopwatch.StartNew();
            var nextRefresh = 0;

            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(40, ct);

                    if (stopwatch.Elapsed.TotalSeconds >= nextRefresh)
                    {
                        Dirty = true;
                        nextRefresh++;
                    }

                    if (Dirty)
                    {
                        Dirty = false;
                        RenderSnapshot(Manager.GetDashboardSnapshot());
                    }

                    while (ConsoleBuffer.Lines.Reader.TryRead(out var line))
                    {
                        ct.ThrowIfCancellationRequested();
                        LogWindow.WriteLine(line.Text, line.Color);
                    }

                    var resized = Console.WindowWidth != width || Console.WindowHeight != height;
                    if (resized)
                    {
                        width = Console.WindowWidth;
                        height = Console.WindowHeight;
                    }
                    screen.Render(resized);

                    if (Console.KeyAvailable && await HandleKeyAsync(screen, Console.ReadKey(true).Key))
                        break;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }

        }, ct);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (Cts == null)
            return;
        var source = Cts;
        await source.CancelAsync();
        try { if (Worker != null) await Worker.WaitAsync(cancellationToken); }
        finally { source.Dispose(); Cts = null; }
    }

    private static bool CanRenderConsole()
    {
        try
        {
            return !Console.IsOutputRedirected && Console.WindowWidth >= 10;
        }
        catch (IOException)
        {
            return false;
        }
    }

    public void WriteInfo(string message) => LogWindow.WriteLine(message);

    public void WriteError(string message, Exception? exception = null)
    {
        LogWindow.WriteLine(message, ConsoleColor.Red);
        if (exception is not null)
            LogWindow.WriteLine(exception.ToString(), ConsoleColor.Red);
    }

    private void RenderSnapshot(FabricDashboardSnapshot snapshot)
    {
        LogWindow.Title = NameGetter.Name;
        foreach (var alert in (snapshot.TrafficAlerts ?? []).Where(a => a.Sequence > LastTrafficAlert).OrderBy(a => a.Sequence))
        {
            var user = alert.UserId is { } id ? $" user={id}" : string.Empty;
            LogWindow.WriteLine($"{alert.At:HH:mm:ss} [{alert.Level}] {alert.ConnectionId} {alert.Application}: {alert.Reason}{user}", alert.Level switch { ApiTrafficLevel.Alarm => ConsoleColor.Red, ApiTrafficLevel.Normal => ConsoleColor.Green, _ => ConsoleColor.Yellow });
            LastTrafficAlert = alert.Sequence;
        }

        ConnectionsWindow.SetItems(
        [
            .. snapshot.Connections.Select(connection => new ColorLine
            {
                Text = $"Node {connection.ConnectionId} S:{FormatSpeed(connection.SentBytesPerSecond)} R:{FormatSpeed(connection.ReceivedBytesPerSecond)} {connection.DisplayName}",
                Color = connection.ApiTraffic?.Level switch { ApiTrafficLevel.Alarm => ConsoleColor.Red, ApiTrafficLevel.Warning => ConsoleColor.Yellow, ApiTrafficLevel.Stale => ConsoleColor.DarkGray, ApiTrafficLevel.Normal => ConsoleColor.Green, _ => ConsoleColor.White }
            })
        ]);

        SubscriptionsWindow.SetItems(
        [
            .. snapshot.Connections.Where(c => c.ApiTraffic != null).SelectMany(c => new ColorLine[] { new ColorLine
            {
                Text = $"API {c.ConnectionId} [{c.ApiTraffic!.Level}] {c.ApiTraffic.Traffic.RequestsPerSecond:F1} req/s, HTTP {c.ApiTraffic.Traffic.HttpRequestsTotal} WSS {c.ApiTraffic.Traffic.WssCallsTotal} total, {c.ApiTraffic.Traffic.ActiveWssConnections} sockets, {c.ApiTraffic.Reason}",
                Color = c.ApiTraffic.Level switch { ApiTrafficLevel.Alarm => ConsoleColor.Red, ApiTrafficLevel.Warning => ConsoleColor.Yellow, ApiTrafficLevel.Stale => ConsoleColor.DarkGray, _ => ConsoleColor.Green }
            }, new ColorLine { Text = $"  Fail {c.ApiTraffic.Traffic.FailurePercent:F1}% Rejected {c.ApiTraffic.Traffic.RejectedPercent:F1}% HTTP {c.ApiTraffic.Traffic.HttpAverageMilliseconds}ms Actors {c.ApiTraffic.Traffic.ActiveActors}, peak {c.ApiTraffic.Traffic.PeakActorPerSecond:F1}/s" },
                new ColorLine { Text = $"  HTTP declared RX {Rate(c.ApiTraffic.Traffic.HttpDeclaredReceivedBytes, c.ApiTraffic.Traffic)} TX {Rate(c.ApiTraffic.Traffic.HttpDeclaredSentBytes, c.ApiTraffic.Traffic)} WSS RX {Rate(c.ApiTraffic.Traffic.WssReceivedBytes, c.ApiTraffic.Traffic)} TX {Rate(c.ApiTraffic.Traffic.WssSentBytes, c.ApiTraffic.Traffic)}" } }),
            .. snapshot.Services.Select(service => new ColorLine
            {
                Text = $"{service.ServiceId} S:{FormatSpeed(service.SentBytesPerSecond)} R:{FormatSpeed(service.ReceivedBytesPerSecond)} {service.SessionCount} sessions {service.UserCount} users"
            })
        ]);
    }

    private async Task<bool> HandleKeyAsync(Screen screen, ConsoleKey key)
    {
        switch (key)
        {
            case ConsoleKey.Q:
                return true;
            case ConsoleKey.R:
                WriteInfo("Restarting, please wait");
                await Manager.DisconnectAllAsync();
                break;
            case ConsoleKey.C:
                LogWindow.SetItems([]);
                break;
            case ConsoleKey.S:
                WriteInfo("Showing stats");
                break;
            case ConsoleKey.Tab:
                screen.SelectNext();
                break;
            case ConsoleKey.UpArrow:
                screen.Up();
                break;
            case ConsoleKey.DownArrow:
                screen.Down();
                break;
        }

        return false;
    }

    private static string Rate(long bytes, ApiTrafficSnapshot snapshot) => FormatSpeed((long)(bytes * 1000.0 / Math.Max(1L, snapshot.WindowMilliseconds)));

    private static string FormatSpeed(long bytes) => bytes switch
    {
        < 1024 => $"{bytes}b/sec",
        < 1024 * 1024 => $"{bytes / 1024}kb/sec",
        < 1024L * 1024 * 1024 => $"{bytes / (1024 * 1024)}mb/sec",
        < 1024L * 1024 * 1024 * 1024 => $"{bytes / (1024L * 1024 * 1024)}gb/sec",
        _ => $"{bytes / (1024L * 1024 * 1024 * 1024)}tb/sec"
    };
}
