using gAPI.Core.Ids;
using gAPI.Core.Server.Dtos;
using gAPI.Core.Server.Interfaces;
using Microsoft.Extensions.Logging;
using System.Net.Sockets;

namespace gAPI.Core.Server.Fabric;

public sealed partial class BusFabricClient
{

    TcpClient? Tcp;
    NetworkStream? Stream;

    public FabricManagerId FabricManagerId { get; private set; } = new FabricManagerId("Local");
    public FabricBusConnectionId FabricConnectionId { get; private set; } = new FabricBusConnectionId(-1);
    public bool IsConnected => Tcp?.Connected == true && Sender.Ready;
    public bool AnnounceConnectionOnConsole { get; set; } = true;
    public bool IsFabricConfirmed => IsConnected && Volatile.Read(ref fabricConfirmed);
    private bool fabricConfirmed;

    private CancellationToken? LifeCycleCt;
    private IFabricBaseBusConnection? BusConnection;

    CancellationTokenSource? ConnectedCts;
    bool RunningRequested;
    private readonly SemaphoreSlim ConnectingGate = new(1);
    private static readonly TimeSpan ReconnectRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SubscriptionAckTimeout = TimeSpan.FromSeconds(5);

    private CancellationToken GetConnectionCancellation()
    {
        try { return Volatile.Read(ref ConnectedCts)?.Token ?? new CancellationToken(canceled: true); }
        catch (ObjectDisposedException) { return new CancellationToken(canceled: true); }
    }

    public void Start(IFabricBaseBusConnection busConnection, CancellationToken ct)
    {
        LifeCycleCt = ct;
        BusConnection = busConnection;
        _ = Task.Run(async () =>
        {
            try
            {
                await ConnectAsync();
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "ConnectAsync");
            }
        });
    }

    public async Task WaitForConnectionAsync(CancellationToken ct)
    {
        while (IsConnected == false)
        {
            ct.ThrowIfCancellationRequested();
            await ConnectAsync();
        }
    }
    private async Task ConnectAsync()
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} ConnectAsync()", DateTime.Now.ToString("HH:mm:ss.fff"));

        await ConnectingGate.WaitAsync();
        try
        {
            RunningRequested = true;
            await Gated_ConnectAsync();
        }
        finally
        {
            ConnectingGate.Release();
        }
    }
    private async Task Gated_ConnectAsync()
    {
        while (RunningRequested == true && ConnectedCts == null)
        {
            try
            {
                // The sender writes a frame synchronously. A blocked socket must not retain
                // an in-flight pooled message indefinitely after caller cancellation.
                Volatile.Write(ref fabricConfirmed, false);
                Tcp = new TcpClient { SendTimeout = 15_000 };
                Tcp.Connect(Host, Port);
                Stream = Tcp.GetStream();
                var connectionSocket = Tcp;
                // The sender flushes each frame. Discard a failed frame's buffered tail
                // when the socket closes instead of flushing it again via Dispose.
                var writer = new BinaryWriter(new BufferedStream(Stream, 16 * 1024));
                // Keep read-ahead separate from the independently flushed writer.
                var reader = new BinaryReader(new BufferedStream(Stream, 16 * 1024));

                var connectedCts = new CancellationTokenSource();
                ConnectedCts = connectedCts;

                var senderTask = Sender.SendKernel(writer, connectedCts.Token);
                var receiverTask = Task.Run(async () => { await ReceiveKernel(reader, connectedCts.Token); });

                if (Logger.IsEnabled(LogLevel.Trace))
                    Logger.LogTrace("{now} ConnectAsync() Connected!", DateTime.Now.ToString("HH:mm:ss.fff"));

                _ = Task.Run(async () =>
                {
                    try
                    {
                        try
                        {
                            await Task.WhenAny(senderTask, receiverTask);
                            connectedCts.Cancel();
                            // Cancellation alone does not wake a synchronous socket read.
                            connectionSocket.Dispose();
                            await Task.WhenAll(senderTask, receiverTask);
                        }
                        catch (Exception ex)
                        {
                            if (Logger.IsEnabled(LogLevel.Warning))
                                Logger.LogWarning(ex, "Gated_ConnectAsync exception 1: disconnected most likely");
                        }

                        if (RunningRequested)
                            await ReconnectAsync();
                    }
                    catch (OperationCanceledException) when (LifeCycleCt?.IsCancellationRequested == true)
                    {
                    }
                    catch (Exception ex)
                    {
                        Logger.LogError(ex, "Gated_ConnectAsync");
                        while (RunningRequested && LifeCycleCt?.IsCancellationRequested != true)
                        {
                            try
                            {
                                await Task.Delay(ReconnectRetryDelay, LifeCycleCt ?? CancellationToken.None);
                                await ReconnectAsync();
                                break;
                            }
                            catch (OperationCanceledException) when (LifeCycleCt?.IsCancellationRequested == true)
                            {
                                break;
                            }
                            catch (Exception retryException)
                            {
                                Logger.LogError(retryException, "ReconnectAsync retry failed.");
                            }
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                // Is niet bereikbaar, niet loggen
                if (Logger.IsEnabled(LogLevel.Trace))
                    Logger.LogTrace(ex, "Gated_ConnectAsync");

                try
                {
                    ConnectedCts?.Cancel();
                    ConnectedCts?.Dispose();
                    ConnectedCts = null;
                    Stream?.Dispose();
                    Tcp?.Dispose();
                }
                catch (Exception ex2)
                {
                    Logger.LogError(ex2, "Gated_ConnectAsync catch");
                }

                await Task.Delay(ReconnectRetryDelay, LifeCycleCt ?? CancellationToken.None);
            }
        }
    }

    private async Task ReconnectAsync()
    {
        if (Logger.IsEnabled(LogLevel.Error))
            Logger.LogError("{now} Reconnecting FabricClient ....",
                DateTime.Now.ToString("HH:mm:ss.fff"));

        await ConnectingGate.WaitAsync();
        try
        {
            await Gated_ReconnectAsync();
        }
        finally
        {
            ConnectingGate.Release();
        }
    }
    private async Task Gated_ReconnectAsync()
    {
        if (BusConnection == null || LifeCycleCt == null)
            throw new Exception("Not initialized");

        await Gated_DisconnectAsync();
        await BusConnection.OnDisconnectedAsync(LifeCycleCt.Value);

        await Task.Delay(ReconnectRetryDelay, LifeCycleCt.Value);

        await Gated_ConnectAsync();
        await BusConnection.OnRestoreSubscriptionsAsync(LifeCycleCt.Value);

        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Reconnecting BusFabricClient DONE", DateTime.Now.ToString("HH:mm:ss.fff"));
    }
    private async Task Gated_DisconnectAsync()
    {
        if (ConnectedCts == null)
            return;

        await ResetActivityAsync();

        await ConnectedCts.CancelAsync();

        Stream?.Dispose();
        Stream = null;

        Tcp?.Dispose();
        Tcp = null;

        ConnectedCts.Dispose();
        ConnectedCts = null;
    }

    public async Task<ServiceSubscriptionId> BusSubscribeAsync(IFabricBaseBusConnection busConnection, object implementation, ServiceId serviceId, ServiceSubscriptionId serviceSubscriptionId, CancellationToken ct)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace(
                "BusSubscribeAsync({baseBusConnection},{implementation},{subscribe})",
                busConnection,
                implementation,
                serviceId);

        await WaitForConnectionAsync(ct);

        //var service = BusServiceSubscriptionIds.GetOrAdd(serviceId, a => new ConcurrentDictionary<object, ServiceSubscriptionId>(ReferenceEqualityComparer.Instance));
        //var serviceSubscriptionId = service.GetOrAdd(implementation, a => ServiceSubscriptionId.New());

        var message = new BusSubscribeDto(serviceSubscriptionId, serviceId, busConnection.BusConnectionId);

        var completion = new TaskCompletionSource<BusSubscribeAckDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (BusSubscribeTcss.TryAdd(serviceSubscriptionId, completion) == false)
        {
            Logger.LogError("Cannot add completion");
            throw new Exception("Cannot add to cache");
        }

        try
        {
            await Sender.Send_BusSubscribe_ToFabricAsync(message, ct);

            var ack = await completion.Task.WaitAsync(SubscriptionAckTimeout, ct);

            if (implementation is IBusServiceSubscription implementationSubscription)
            {
                await implementationSubscription.OnSubscribedAsync(message.ServiceId, message.ServiceSubscriptionId, ct);
            }
        }
        finally
        {
            BusSubscribeTcss.TryRemove(message.ServiceSubscriptionId, out _);
        }

        return serviceSubscriptionId;
    }
    public async Task BusUnsubscribeAsync(IFabricBaseBusConnection busConnection, object implementation, ServiceId serviceId, ServiceSubscriptionId serviceSubscriptionId, CancellationToken ct)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace(
                "BusUnsubscribeAsync({baseBusConnection},{implementation},{subscribe})",
                busConnection,
                implementation,
                serviceId);

        var message = new BusUnsubscribeDto(serviceSubscriptionId, serviceId, busConnection.BusConnectionId);

        if (!IsConnected)
        {
            Logger.LogDebug(
                "Removing bus subscription {ServiceSubscriptionId} locally because Fabric is disconnected.",
                serviceSubscriptionId);
            await NotifyUnsubscribedAsync(implementation, message, ct).ConfigureAwait(false);
            return;
        }

        var completion = new TaskCompletionSource<BusUnsubscribeAckDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (BusUnsubscribeTcss.TryAdd(message.ServiceSubscriptionId, completion) == false)
        {
            Logger.LogError("Cannot add completion");
            throw new Exception("Cannot add to cache");
        }

        try
        {
            await Sender.Send_BusUnsubscribe_ToFabricAsync(message, ct);

            await completion.Task.WaitAsync(SubscriptionAckTimeout, ct);
            await NotifyUnsubscribedAsync(implementation, message, ct).ConfigureAwait(false);
        }
        catch (TimeoutException ex) when (IsConnected)
        {
            Logger.LogWarning(
                ex,
                "Fabric did not acknowledge removal of bus subscription {ServiceSubscriptionId} within {TimeoutSeconds}s.",
                serviceSubscriptionId,
                SubscriptionAckTimeout.TotalSeconds);
            await NotifyUnsubscribedAsync(implementation, message, ct).ConfigureAwait(false);
            throw;
        }
        catch when (!IsConnected)
        {
            Logger.LogDebug(
                "Fabric disconnected while removing bus subscription {ServiceSubscriptionId}; keeping the local removal.",
                serviceSubscriptionId);
            await NotifyUnsubscribedAsync(implementation, message, ct).ConfigureAwait(false);
        }
        finally
        {
            BusUnsubscribeTcss.TryRemove(message.ServiceSubscriptionId, out _);
        }
    }

    private async Task NotifyUnsubscribedAsync(
        object implementation,
        BusUnsubscribeDto message,
        CancellationToken ct)
    {
        if (implementation is not IBusServiceSubscription subscription)
            return;

        try
        {
            await subscription.OnUnsubscribedAsync(
                message.ServiceId,
                message.ServiceSubscriptionId,
                ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "OnUnsubscribedAsync");
        }
    }
}
