using gAPI.Core.Dtos;
using gAPI.Core.Helpers;
using gAPI.Core.Ids;
using gAPI.Core.Server.Collections;
using gAPI.Core.Server.Backplane;
using gAPI.Core.Server.Config;
using gAPI.Core.Server.Enums;
using gAPI.Core.Server.Helpers;
using gAPI.Core.Server.Interfaces;
using gAPI.Core.Server.Logs;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Net.Sockets;

namespace gAPI.Core.Server.Fabric;

// Deze class houd alle communicatie consistentie in de gate, en routeert alles. Voor de WssServerConnection is dit gewoon het doorgeef luik "doe call naar client"
// De fabricReceiver is wel autonoom wat betreft de afhandeling richting fabric, dus als er een bericht terug moet naar de fabric doet hij dit zelf.
// De fabricSender is zo dom mogelijk
public sealed class FabricClient
{
    public FabricClient(
        SessionCache sessionCache,
        StreamingCache streamingCache,
        ServerLogQueue serverLogQueue,
        ServerConnectionCollection connections,
        ServiceSubscriptionCollection serviceSubscriptions,
        ILoggerFactory loggerFactory,
        ServerConfig config,
        IBackplaneTransportFactory? backplaneFactory = null)
    {
        Sender = new FabricClientSender(this, loggerFactory);

        LocalSessionCache = sessionCache;
        StreamingCache = streamingCache;
        ServerLogQueue = serverLogQueue;
        Connections = connections;
        ServiceSubscriptions = serviceSubscriptions;
        Logger = loggerFactory.CreateLogger<FabricClient>();
        Config = config;
        BackplaneFactory = backplaneFactory;

        if (backplaneFactory != null)
        {
            if (!string.IsNullOrWhiteSpace(config.FabricConnectionString))
                throw new InvalidOperationException("Configure either a broker backplane or FabricConnection, not both.");
            UseFabric = true;
        }
        else if (!string.IsNullOrEmpty(config.FabricConnectionString))
        {
            if (config.FabricConnectionString.Contains('='))
            {
                var parts = config.FabricConnectionString!.Split(';')
                    .Where(x => x.Contains('='))
                    .Select(x => x.Split(['='], 2))
                    .ToDictionary(x => x[0].Trim(), x => x[1].Trim(), StringComparer.OrdinalIgnoreCase);

                if (!parts.TryGetValue("Server", out var host))
                    throw new Exception("Fabric ConnectionString must contain 'Server' parameter");
                if (!parts.TryGetValue("Port", out var portString))
                    throw new Exception("Fabric ConnectionString must contain 'Port' parameter");
                if (!int.TryParse(portString, out var port))
                    throw new Exception("Fabric ConnectionString 'Port' parameter must be an int");

                Host = host;
                Port = port;
            }
            else if (Uri.TryCreate(config.FabricConnectionString, UriKind.Absolute, out var uri))
            {
                Host = uri.Host;
                Port = uri.Port > 0 ? uri.Port : 9000;
            }
            else if (config.FabricConnectionString.Contains(':'))
            {
                var split = config.FabricConnectionString.Split(':');
                Host = split[0].Trim();
                Port = int.TryParse(split[1].Trim(), out var p) ? p : 9000;
            }
            else
            {
                Host = config.FabricConnectionString.Trim();
                Port = 9000;
            }

            UseFabric = true;
        }
        else
        {
            UseFabric = false;
        }
    }

    readonly ILogger Logger;

    public ServerConfig Config { get; }
    public gAPI.Core.Server.Dashboard.ApiTrafficMetrics ApiTraffic { get; } = new();
    private int ApiTrafficSendPending;

    readonly string Host = string.Empty;
    readonly int Port;
    readonly bool UseFabric;
    readonly IBackplaneTransportFactory? BackplaneFactory;
    BrokerBackplane? Backplane;

    readonly StreamingCache StreamingCache;
    readonly ServerLogQueue ServerLogQueue;
    readonly ConcurrentDictionary<RequestId, CancellationTokenSourceDispose> Timeouts = [];
    readonly ConcurrentDictionary<SessionId, TaskCompletionSource<string?>> PendingGetSessionRequests = [];
    readonly ConcurrentDictionary<ServiceSubscriptionId, TaskCompletionSource<SubscribeAckDto>> PendingBackplaneSubscriptions = [];
    readonly ConcurrentDictionary<RequestId, TaskCompletionSource<SendRequestDoneDto>> PendingSendRequestDones = [];
    readonly ConcurrentDictionary<RequestId, TaskCompletionSource<InvokeRequestAckDto>> PendingInvokeRequestAcks = [];
    readonly ConcurrentDictionary<RequestId, TaskCompletionSource<InvokeRequestDoneDto>> PendingInvokeRequestDones = [];

    readonly SessionCache LocalSessionCache;

    readonly ServerConnectionCollection Connections;
    readonly ServiceSubscriptionCollection ServiceSubscriptions;

    readonly FabricClientSender Sender;
    TcpClient? Tcp;
    NetworkStream? Stream;

    CancellationTokenSource? ConnectedCts;
    private bool RunningRequested;
    private CancellationToken? LifeCycleCt;
    SemaphoreSlim ConnectingGate = new SemaphoreSlim(1);

    public FabricManagerId FabricManagerId { get; private set; } = new FabricManagerId("Local");
    public FabricConnectionId FabricConnectionId { get; private set; } = new FabricConnectionId(-1);
    public bool IsConnected => (Tcp?.Connected == true || Backplane != null) && Sender.Ready;

    #region Connection

    public void Start(CancellationToken ct)
    {
        LifeCycleCt = ct;
        if (UseFabric == false)
            return;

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
        if (UseFabric == false)
            return;
        while (IsConnected == false)
        {
            ct.ThrowIfCancellationRequested();
            await ConnectAsync();
            if (BackplaneFactory != null && !IsConnected) await Task.Delay(10, ct);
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
        if (BackplaneFactory != null)
        {
            await Gated_ConnectBackplaneAsync();
            return;
        }
        while (RunningRequested == true && ConnectedCts == null)
        {
            try
            {
                Tcp = new TcpClient { SendTimeout = 15_000 };
                var connectionSocket = Tcp;
                Tcp.Connect(Host, Port);
                Stream = Tcp.GetStream();
                var reader = new BinaryReader(Stream);
                // Flush each frame in the send loop; never replay a failed frame's buffered tail.
                var writer = new BinaryWriter(new BufferedStream(Stream, 16 * 1024));
                ConnectedCts = new CancellationTokenSource();
                var connectedCts = ConnectedCts;

                var loggerTask = Task.Run(async () => { await LoggerKernel(ServerLogQueue, connectedCts.Token); });
                var receiverTask = Task.Run(async () => { await ReceiveKernel(reader, connectedCts.Token); });
                var senderTask = Task.Run(async () => { await Sender.SendKernel(writer, connectedCts.Token); });

                if (Logger.IsEnabled(LogLevel.Trace))
                    Logger.LogTrace("{now} ConnectAsync() Connected!", DateTime.Now.ToString("HH:mm:ss.fff"));

                _ = Task.Run(async () =>
                {
                    try
                    {
                        try
                        {
                            await Task.WhenAny(senderTask, receiverTask, loggerTask);
                            connectedCts.Cancel();
                            // Wake a synchronous read if the sender or logger ended first.
                            connectionSocket.Dispose();
                            await Task.WhenAll(senderTask, receiverTask, loggerTask);
                        }
                        catch (Exception ex)
                        {
                            if (Logger.IsEnabled(LogLevel.Warning))
                                Logger.LogWarning(ex, "Gated_ConnectAsync exception 1: disconnected most likely");
                        }

                        if (RunningRequested)
                            await ReconnectAsync();
                    }
                    catch (Exception ex)
                    {
                        Logger.LogError(ex, "Gated_ConnectAsync exception 2");
                    }
                });
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Gated_ConnectAsync exception 3");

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
                    Logger.LogError(ex2, "Gated_ConnectAsync exception 4");
                }

                await Task.Delay(TimeSpan.FromSeconds(5));
            }
        }
    }


    private async Task Gated_ConnectBackplaneAsync()
    {
        if (ConnectedCts != null || BackplaneFactory == null || !RunningRequested) return;
        var ct = LifeCycleCt ?? CancellationToken.None;
        while (RunningRequested && !ct.IsCancellationRequested)
        {
            var connected = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var member = Guid.NewGuid().ToString("N");
            var router = new BrokerBackplane(BackplaneFactory.Create(), member, LocalSessionCache,
                Config.MaxPackageSize ?? 512 * 1024, async (frame, token) =>
                {
                    using var reader = new BinaryReader(new MemoryStream(frame, false));
                    await ReceiveKernel(reader, token, singleFrame: true);
                }, Logger);
            try
            {
                FabricManagerId = new(member);
                FabricConnectionId = new(BitConverter.ToInt64(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)) & long.MaxValue);
                await router.ConnectAsync(connected.Token);
                ConnectedCts = connected;
                Backplane = router;
                var senderTask = Task.Run(() => Sender.SendKernel(null, connected.Token, router.SendFromClientAsync));
                var receiverTask = router.WaitForDisconnectAsync(connected.Token);
                var loggerTask = Task.Run(() => LoggerKernel(ServerLogQueue, connected.Token));
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.WhenAny(senderTask, receiverTask, loggerTask);
                        await connected.CancelAsync();
                        await Task.WhenAll(senderTask, receiverTask, loggerTask);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        Logger.LogWarning(ex, "Realtime backplane disconnected.");
                    }
                    catch (OperationCanceledException) { }
                    finally
                    {
                        if (RunningRequested && !ct.IsCancellationRequested)
                            await ReconnectAsync();
                    }
                });
                return;
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Could not connect realtime backplane.");
                await connected.CancelAsync();
                await router.DisposeAsync();
                connected.Dispose();
                if (ct.IsCancellationRequested) return;
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }
    private async Task LoggerKernel(ServerLogQueue serverLogQueue, CancellationToken ct)
    {
        await foreach (var item in serverLogQueue.ReadAllAsync(ct))
        {
            try
            {
                //await Sender.Send_Log_ToFabricAsync(item, ct);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "LoggerKernel");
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
        if (LifeCycleCt == null)
            throw new Exception("Not initialized");

        if (UseFabric == false)
            return;

        //if (RunningRequested == false || ConnectedCts != null)
        //    return;

        foreach (var wssConnection in Connections.All)
        {
            await wssConnection.Send_OnDisconnected_ToClientAsync(LifeCycleCt.Value);
        }
        await Gated_DisconnectAsync();

        await Task.Delay(TimeSpan.FromSeconds(5));

        await Gated_ConnectAsync();
        foreach (var wssConnection in Connections.All)
        {
            await wssConnection.Send_OnRestoreSubscriptions_ToClientAsync(LifeCycleCt.Value);
        }

        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Reconnecting FabricClient DONE", DateTime.Now.ToString("HH:mm:ss.fff"));
    }

    private async Task DisconnectAsync()
    {
        if (Logger.IsEnabled(LogLevel.Error))
            Logger.LogError(
                "Disconnecting FabricClient {Id}",
                FabricConnectionId);

        await ConnectingGate.WaitAsync();
        try
        {
            RunningRequested = false;
            await Gated_DisconnectAsync();
        }
        finally
        {
            ConnectingGate.Release();
        }
    }
    private async Task Gated_DisconnectAsync()
    {
        if (ConnectedCts == null)
            return;

        await ResetActivity();

        await ConnectedCts.CancelAsync();

        if (Backplane != null)
        {
            await Backplane.DisposeAsync();
            Backplane = null;
        }
        Stream?.Dispose();
        Stream = null;

        Tcp?.Dispose();
        Tcp = null;

        ConnectedCts.Dispose();
        ConnectedCts = null;
    }

    private async Task ResetActivity()
    {
        foreach (var item in Timeouts.Keys)
        {
            if (Timeouts.TryRemove(item, out var timeout))
            {
                await timeout.CancelAsync();
                timeout.Dispose();
            }
        }
        foreach (var key in PendingBackplaneSubscriptions.Keys)
        {
            if (PendingBackplaneSubscriptions.TryRemove(key, out var subscription)) subscription.TrySetCanceled();
        }
        foreach (var key in PendingGetSessionRequests.Keys)
        {
            if (PendingGetSessionRequests.TryRemove(key, out var handler))
            {
                handler.TrySetCanceled();
            }
        }
        foreach (var key in PendingSendRequestDones.Keys)
        {
            if (PendingSendRequestDones.TryRemove(key, out var handler))
            {
                handler.TrySetCanceled();
            }
        }
        foreach (var key in PendingInvokeRequestAcks.Keys)
        {
            if (PendingInvokeRequestAcks.TryRemove(key, out var handler))
            {
                handler.TrySetCanceled();
            }
        }
        foreach (var key in PendingInvokeRequestDones.Keys)
        {
            if (PendingInvokeRequestDones.TryRemove(key, out var handler))
            {
                handler.TrySetCanceled();
            }
        }

        // Shared streaming handler
        foreach (var key in StreamingCache.StreamingRequestHandlers.Keys)
        {
            if (StreamingCache.StreamingRequestHandlers.TryRemove(key, out var handler))
            {
                await handler.DisposeAsync();
            }
        }
        foreach (var key in StreamingCache.StreamingResponseHandlers.Keys)
        {
            if (StreamingCache.StreamingResponseHandlers.TryRemove(key, out var handler))
            {
                handler.Invoke(new StreamingHandler(true, true, new ExceptionDto("Connection failed"), PooledBuffer.Empty));
            }
        }
    }

    #endregion

    #region Subscription

    public async Task SubscribeAsync(IServiceSubscription serviceSubscription, CancellationToken ct)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace(
                "SubscribeAsync({SseServiceSubscription})",
                serviceSubscription);

        await WaitForConnectionAsync(ct);

        var request = new SubscribeDto(
            serviceSubscription.Id,
            serviceSubscription.ServiceId,
            serviceSubscription.UserId,
            serviceSubscription.SessionId);

        if (UseFabric == false)
        {
            await Received_SubscribeAck_FromFabric(
                new SubscribeAckDto(
                    request,
                    false,
                    null),
                ct);
            return;
        }

        if (BackplaneFactory == null)
        {
            await Sender.Send_Subscribe_ToFabricAsync(request, ct);
            return;
        }

        // SSE sends its connection IDs only after the distributed subscription is known.
        var confirmation = new TaskCompletionSource<SubscribeAckDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!PendingBackplaneSubscriptions.TryAdd(request.ServiceSubscriptionId, confirmation))
            throw new InvalidOperationException("Subscription is already pending.");
        try
        {
            await Sender.Send_Subscribe_ToFabricAsync(request, ct);
            var ack = await confirmation.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
            if (ack.Cancelled) throw new OperationCanceledException(ct);
            if (ack.Exception != null) throw new RemoteException(ack.Exception);
        }
        finally { PendingBackplaneSubscriptions.TryRemove(request.ServiceSubscriptionId, out _); }
    }
    public async Task UnsubscribeAsync(IServiceSubscription serviceSubscription, CancellationToken ct)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace(
                "UnsubscribeAsync({SseServiceSubscription})",
                serviceSubscription);

        await WaitForConnectionAsync(ct);

        var request = new UnsubscribeDto(
            serviceSubscription.Id,
            serviceSubscription.ServiceId,
            serviceSubscription.UserId,
            serviceSubscription.SessionId
        );

        if (UseFabric == false)
        {
            await Received_UnsubscribeAck_FromFabric(
                new UnsubscribeAckDto(
                    request,
                    false,
                    null),
                ct);
            return;
        }

        await Sender.Send_Unsubscribe_ToFabricAsync(request, ct);
    }

    #endregion

    #region Session

    public async Task UpdateSession(SessionId sessionId, string? cookieData, CancellationToken ct)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("UpdateSession");

        if (UseFabric == false)
        {
            LocalSessionCache.AddOrUpdate(sessionId, cookieData);
            return;
        }

        await WaitForConnectionAsync(ct);

        var updateSessionDto = new UpdateSessionDto(sessionId, cookieData);
        await Sender.Send_UpdateSession_ToFabricAsync(updateSessionDto, ct, BackplaneFactory != null);
    }
    public async Task ClearSession(SessionId sessionId, CancellationToken ct)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} ClearSession({sessionId})", DateTime.Now.ToString("HH:mm:ss.fff"), sessionId);

        if (UseFabric == false)
        {
            LocalSessionCache.Remove(sessionId);
            return;
        }

        await WaitForConnectionAsync(ct);

        var clearSessionDto = new SendClearSessionDto(sessionId);
        await Sender.Send_ClearSession_ToFabricAsync(clearSessionDto, ct);
    }
    public async Task<string?> GetSessionCookieData(string sessionIdString, CancellationToken ct)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("GetSessionCookieData");

        var sessionId = new SessionId(sessionIdString);

        // als er geen fabric is
        if (UseFabric == false)
        {
            if (LocalSessionCache.TryConsume(sessionId, out var cookieData))
                return cookieData;
            return null;
        }

        await WaitForConnectionAsync(ct);

        // Maak een TaskCompletionSource aan voor deze specifieke sessie
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!PendingGetSessionRequests.TryAdd(sessionId, completion))
            return null;

        try
        {
            var getSessionDto = new SendGetSessionCookieDataDto(sessionId);
            await Sender.Send_GetSession_ToFabricAsync(getSessionDto, ct);

            return await completion.Task.WaitAsync(ct);
        }
        catch (OperationCanceledException ex)
        {
            Logger.LogError(ex, "cancelled");
            // Log hier eventueel dat er een time-out of annulering heeft plaatsgevonden
            return null;
        }
        finally
        {
            // Zorg dat we de sessie altijd netjes opruimen uit de dictionary
            PendingGetSessionRequests.TryRemove(sessionId, out _);
        }
    }

    #endregion

    #region Receiver Fabric

    private async Task PublishApiTrafficAsync(CancellationToken ct)
    {
        try
        {
            // One outstanding diagnostic sample; a blocked/disconnected sender cannot accumulate telemetry.
            await Sender.SendApiTrafficSnapshotAsync(ApiTraffic.Capture(Connections.All.Count()), ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Logger.LogDebug(ex, "Fabric analytics sample was not sent.");
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        finally { Volatile.Write(ref ApiTrafficSendPending, 0); }
    }

    public async Task ReceiveKernel(BinaryReader BinaryReader, CancellationToken ct, bool singleFrame = false)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var messageType = FabricConverter.ReadHostToClientMessageType(BinaryReader);

                if (Logger.IsEnabled(LogLevel.Trace))
                    Logger.LogTrace("{now} ReceiveKernel(messageType = {messageType})", DateTime.Now.ToString("HH:mm:ss.fff"), messageType);

                switch (messageType)
                {
                    case FabricHostToClientMessageEnum.RequestApiTrafficSnapshot:
                        if (Interlocked.CompareExchange(ref ApiTrafficSendPending, 1, 0) == 0)
                            _ = PublishApiTrafficAsync(ct);
                        break;

                    case FabricHostToClientMessageEnum.RequestConnectionDisplayName:
                        await Sender.SendConnectionDisplayNameAsync(ct);
                        break;

                    case FabricHostToClientMessageEnum.SynchronizeFabricIds:
                        var synchronizeFabricIds = BinaryReader.ReadSynchronizeFabricIdsDto(Config.MaxPackageSize ?? 512 * 1024);
                        Receive_SynchronizeFabricIds_FromFabricAsync(synchronizeFabricIds, ct);
                        break;

                    case FabricHostToClientMessageEnum.SubscribeAck:
                        var subscribeAck = BinaryReader.ReadSubscribeAckDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Received_SubscribeAck_FromFabric(subscribeAck, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Received_SubscribeAck_FromFabric({message})", subscribeAck);
                            }
                        }, ct);
                        break;
                    case FabricHostToClientMessageEnum.UnsubscribeAck:
                        var unsubscribeAck = BinaryReader.ReadUnsubscribeAckDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Received_UnsubscribeAck_FromFabric(unsubscribeAck, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Received_UnsubscribeAck_FromFabric({message})", unsubscribeAck);
                            }
                        }, ct);
                        break;

                    case FabricHostToClientMessageEnum.GetSessionCookieDataResponse:
                        var activate = BinaryReader.ReadSendGetSessionCookieDataResponseDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                Receive_GetSessionResponse_FromFabricAsync(activate, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_GetSessionResponse_FromFabricAsync({message})", activate);
                            }
                        }, ct);
                        break;


                    case FabricHostToClientMessageEnum.FabricSendAndForgetRequest:
                        var fabricSendAndForgetRequest = BinaryReader.ReadSendRequestDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Receive_FabricSendAndForgetRequest_FromFabricAsync(fabricSendAndForgetRequest, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_FabricSendAndForgetRequest_FromFabricAsync({message})", fabricSendAndForgetRequest);
                            }
                        }, ct);
                        break;


                    case FabricHostToClientMessageEnum.FabricSendRequest:
                        var fabricSendRequest = BinaryReader.ReadSendRequestDto(Config.MaxPackageSize ?? 512 * 1024);
                        Backplane?.TrackInbound(fabricSendRequest.Routing, false);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Receive_FabricSendRequest_FromFabricAsync(fabricSendRequest, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_FabricSendRequest_FromFabricAsync({message})", fabricSendRequest);
                            }
                        }, ct);
                        break;
                    case FabricHostToClientMessageEnum.FabricSendRequestCancelled:
                        var fabricSendRequestCancelled = BinaryReader.ReadSendRequestCancelledDto(Config.MaxPackageSize ?? 512 * 1024);
                        Backplane?.EndInbound(fabricSendRequestCancelled.Routing.RequestId);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Receive_FabricSendRequestCancelled_FromFabricAsync(fabricSendRequestCancelled, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_FabricSendRequestCancelled_FromFabricAsync({message})", fabricSendRequestCancelled);
                            }
                        }, ct);
                        break;
                    case FabricHostToClientMessageEnum.SendRequestDone:
                        var fabricSendRequestDone = BinaryReader.ReadSendRequestDoneDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                Receive_SendRequestDone_FromFabricAsync(fabricSendRequestDone, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_SendRequestDone_FromFabricAsync({message})", fabricSendRequestDone);
                            }
                        }, ct);
                        break;

                    case FabricHostToClientMessageEnum.FabricInvokeRequest:
                        var fabricInvokeRequest = BinaryReader.ReadInvokeRequestDto(Config.MaxPackageSize ?? 512 * 1024);
                        Backplane?.TrackInbound(fabricInvokeRequest.Routing, true);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Receive_FabricInvokeRequest_FromFabricAsync(fabricInvokeRequest, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_FabricInvokeRequest_FromFabricAsync({message})", fabricInvokeRequest);
                            }
                        }, ct);
                        break;
                    case FabricHostToClientMessageEnum.FabricInvokeRequestCancelled:
                        var fabricInvokeRequestCancelled = BinaryReader.ReadInvokeRequestCancelledDto(Config.MaxPackageSize ?? 512 * 1024);
                        Backplane?.EndInbound(fabricInvokeRequestCancelled.Routing.RequestId);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Receive_FabricInvokeRequestCancelled_FromFabricAsync(fabricInvokeRequestCancelled, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_FabricInvokeRequestCancelled_FromFabricAsync({message})", fabricInvokeRequestCancelled);
                            }
                        }, ct);
                        break;
                    case FabricHostToClientMessageEnum.InvokeRequestAck:
                        var fabricInvokeResponseAck = BinaryReader.ReadInvokeRequestAckDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                Receive_InvokeRequestAck_FromFabricAsync(fabricInvokeResponseAck, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_InvokeRequestAck_FromFabricAsync({message})", fabricInvokeResponseAck);
                            }
                        }, ct);
                        break;
                    case FabricHostToClientMessageEnum.InvokeRequestDone:
                        var fabricInvokeResponseDone = BinaryReader.ReadInvokeRequestDoneDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                Receive_InvokeRequestDone_FromFabricAsync(fabricInvokeResponseDone, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_InvokeRequestDone_FromFabricAsync({message})", fabricInvokeResponseDone);
                            }
                        }, ct);
                        break;

                    case FabricHostToClientMessageEnum.StreamingResponse:
                        var fabricStreamingResponse = BinaryReader.ReadStreamingResponseDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Receive_StreamingResponse_FromFabricAsync(fabricStreamingResponse, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_StreamingResponse_FromFabricAsync({message})", fabricStreamingResponse);
                            }
                        }, ct);
                        break;
                    case FabricHostToClientMessageEnum.StreamingRequest:
                        var fabricStreamingRequest = BinaryReader.ReadStreamingRequestDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Receive_StreamingRequest_FromFabricAsync(fabricStreamingRequest, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_StreamingRequest_FromFabricAsync({message})", fabricStreamingRequest);
                            }
                        }, ct);
                        break;
                }
                if (singleFrame) return;
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(
                "FabricClient #{Id.Value}: Exception occured, restarting fabric client\r\n{ex}",
                FabricConnectionId?.Value,
                ex);
        }
    }

    private void Receive_SynchronizeFabricIds_FromFabricAsync(SynchronizeFabricIdsDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_SynchronizeFabricIds_FromFabricAsync({synchronizeFabricIds})", DateTime.Now.ToString("HH:mm:ss.fff"), message);

        FabricConnectionId = message.FabricConnectionId;
        FabricManagerId = message.FabricManagerId;

        Console.WriteLine($"{DateTime.Now.ToString("HH:mm:ss.fff")} FabricClient {FabricConnectionId.Value} started");
    }
    private void Receive_GetSessionResponse_FromFabricAsync(SendGetSessionCookieDataResponseDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("Receive_GetSessionResponse_FromFabricAsync");

        // Zoek de wachtende taak op en zet het resultaat zodra het antwoord binnen is
        if (PendingGetSessionRequests.TryRemove(message.SessionId, out var completion))
            completion.SetResult(message.CookieData);
    }

    private async Task Received_SubscribeAck_FromFabric(SubscribeAckDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now}: Received_SubscribeAck_FromFabric({ack})", DateTime.Now.ToString("HH:mm:ss.fff"), message);

        if (PendingBackplaneSubscriptions.TryRemove(message.SubscribeDto.ServiceSubscriptionId, out var confirmation))
            confirmation.TrySetResult(message);

        if (ServiceSubscriptions.TryGetServiceSubscription(message.SubscribeDto.ServiceSubscriptionId, out var serviceSubscription))
        {
            await serviceSubscription.Connection.Send_SubscribeAck_ToClientAsync(message, connectionLifecycleCt);
        }
    }
    private async Task Received_UnsubscribeAck_FromFabric(UnsubscribeAckDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now}: Received_UnsubscribeAck_FromFabric({ack})", DateTime.Now.ToString("HH:mm:ss.fff"), message);

        if (ServiceSubscriptions.TryGetServiceSubscription(message.UnsubscribeDto.ServiceSubscriptionId, out var serviceSubscription))
        {
            await serviceSubscription.Connection.Send_UnsubscribeAck_ToClientAsync(message, connectionLifecycleCt);
        }
    }

    private async Task Receive_FabricSendAndForgetRequest_FromFabricAsync(SendRequestDto message, CancellationToken connectionLifecycleCt)
    {
        using (message)
        {
            if (Logger.IsEnabled(LogLevel.Trace))
                Logger.LogTrace("{now} Receive_FabricSendAndForgetRequest_FromFabricAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

            // Routeren naar client(s)
            foreach (var serviceSubscription in ServiceSubscriptions.GetServiceSubscriptions(message.Routing))
            {
                connectionLifecycleCt.ThrowIfCancellationRequested();

                if (message.Routing.IsAuthenticated && serviceSubscription.IsAuthenticated == false ||
                    message.Routing.IsNotAuthenticated && serviceSubscription.IsAuthenticated == true)
                    continue;

                await serviceSubscription.Connection.Send_FabricSendAndForgetRequest_ToClientAsync(message, connectionLifecycleCt);
            }
        }
    }

    private async Task Receive_FabricSendRequest_FromFabricAsync(SendRequestDto message, CancellationToken connectionLifecycleCt)
    {
        using (message)
        {
            if (Logger.IsEnabled(LogLevel.Trace))
                Logger.LogTrace("{now} Receive_FabricSendRequest_FromFabricAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

            var ct = connectionLifecycleCt;
            var called = false;

            // Routeren naar client(s)
            foreach (var serviceSubscription in ServiceSubscriptions.GetServiceSubscriptions(message.Routing))
            {
                ct.ThrowIfCancellationRequested();

                if (message.Routing.IsAuthenticated && serviceSubscription.IsAuthenticated == false ||
                    message.Routing.IsNotAuthenticated && serviceSubscription.IsAuthenticated == true)
                    continue;

                await serviceSubscription.Connection.Send_FabricSendRequest_ToClientAsync(message, ct);
                called = true;
            }

            if (!called)
            {
                await Sender.Send_SendRequestDone_ToFabricAsync(
                    new SendRequestDoneDto(
                        message.Routing,
                        false,
                        message.Routing.ThrowIfNoReceiver ? new ExceptionDto("No receivers found", null, Environment.StackTrace) : null),
                    ct);
            }
        }
    }
    private async Task Receive_FabricSendRequestCancelled_FromFabricAsync(SendRequestCancelledDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_FabricSendRequestCancelled_FromFabricAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

        // Routeren naar client(s)
        foreach (var serviceSubscription in ServiceSubscriptions.GetServiceSubscriptions(message.Routing))
        {
            connectionLifecycleCt.ThrowIfCancellationRequested();

            if (message.Routing.IsAuthenticated && serviceSubscription.IsAuthenticated == false ||
                message.Routing.IsNotAuthenticated && serviceSubscription.IsAuthenticated == true)
                continue;

            await serviceSubscription.Connection.Send_FabricSendRequestCancelled_ToClientAsync(message, connectionLifecycleCt);
        }
    }
    private void Receive_SendRequestDone_FromFabricAsync(SendRequestDoneDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_SendRequestDone_FromFabricAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

        if (PendingSendRequestDones.TryRemove(message.Routing.RequestId, out var completion))
        {
            if (message.Cancelled)
                completion.SetCanceled(connectionLifecycleCt);
            else if (message.Exception != null)
                completion.SetException(new RemoteException(message.Exception));
            else
                completion.SetResult(message);
        }
    }

    private async Task Receive_FabricInvokeRequest_FromFabricAsync(InvokeRequestDto message, CancellationToken connectionLifecycleCt)
    {
        using (message)
        {
            if (Logger.IsEnabled(LogLevel.Trace))
                Logger.LogTrace("{now} Receive_FabricInvokeRequest_FromFabricAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

            var ct = connectionLifecycleCt;
            var called = false;

            // Routeren naar client(s)
            foreach (var serviceSubscription in ServiceSubscriptions.GetServiceSubscriptions(message.Routing))
            {
                ct.ThrowIfCancellationRequested();

                if (message.Routing.IsAuthenticated && serviceSubscription.IsAuthenticated == false ||
                    message.Routing.IsNotAuthenticated && serviceSubscription.IsAuthenticated == true)
                    continue;

                await serviceSubscription.Connection.Send_FabricInvokeRequest_ToClientAsync(message, ct);
                called = true;
            }

            if (!called)
            {
                await Sender.Send_InvokeRequestAck_ToFabricAsync(
                    new InvokeRequestAckDto(
                        message.Routing,
                        false,
                        false,
                        message.Routing.ThrowIfNoReceiver ? new ExceptionDto("No receivers found", null, null) : null),
                    ct);
            }
        }
    }
    private async Task Receive_FabricInvokeRequestCancelled_FromFabricAsync(InvokeRequestCancelledDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_FabricInvokeRequestCancelled_FromFabricAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

        // Routeren naar client(s)
        foreach (var serviceSubscription in ServiceSubscriptions.GetServiceSubscriptions(message.Routing))
        {
            connectionLifecycleCt.ThrowIfCancellationRequested();
            if (message.Routing.IsAuthenticated && serviceSubscription.IsAuthenticated == false ||
                message.Routing.IsNotAuthenticated && serviceSubscription.IsAuthenticated == true)
                continue;

            await serviceSubscription.Connection.Send_FabricInvokeRequestCancelled_ToClientAsync(message, connectionLifecycleCt);
        }
    }
    private void Receive_InvokeRequestAck_FromFabricAsync(InvokeRequestAckDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_InvokeRequestAck_FromFabricAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

        if (PendingInvokeRequestAcks.TryRemove(message.Routing.RequestId, out var completion))
        {
            if (message.Cancelled)
                completion.SetCanceled(connectionLifecycleCt);
            else if (message.Exception != null)
                completion.SetException(new RemoteException(message.Exception));
            else
                completion.SetResult(message);
        }
    }
    private void Receive_InvokeRequestDone_FromFabricAsync(InvokeRequestDoneDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_InvokeRequestAck_FromFabricAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

        if (PendingInvokeRequestDones.TryRemove(message.Routing.RequestId, out var completion))
        {
            if (message.Cancelled)
                completion.SetCanceled(connectionLifecycleCt);
            else if (message.Exception != null)
                completion.SetException(new RemoteException(message.Exception));
            else
                completion.SetResult(message);
        }
    }

    private async Task Receive_StreamingRequest_FromFabricAsync(StreamingRequestDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_StreamingRequest_FromFabricAsync({RequestId}, {ServiceId}, {MethodId}, {index})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId, message.ArgumentIndex);

        if (Timeouts.TryGetValue(message.Routing.RequestId, out var timeout2))
            timeout2.CancelAfter(message.Routing.Timeout);
        var ct = timeout2?.Token ?? connectionLifecycleCt;

        if (message.ArgumentIndex < 0)
        {
            // Sender to Receiver (method response)
            var called = false;
            foreach (var serviceSubscription in ServiceSubscriptions.GetServiceSubscriptions(message.Routing))
            {
                ct.ThrowIfCancellationRequested();

                if (message.Routing.IsAuthenticated && serviceSubscription.IsAuthenticated == false ||
                    message.Routing.IsNotAuthenticated && serviceSubscription.IsAuthenticated == true)
                    continue;

                await serviceSubscription.Connection.Send_FabricStreamingRequest_ToClientAsync(message, ct);
                called = true;
            }

            if (!called)
                await Handle_FabricStreamingResponse_FromClientAsync(
                    new StreamingResponseDto(
                        message.Routing,
                        message.ArgumentIndex,
                        message.StreamId,
                        true,
                        false,
                        message.Routing.ThrowIfNoReceiver ? new ExceptionDto("No clients subscribed", null, Environment.StackTrace) : null,
                        PooledBuffer.Empty),
                    ct);
        }
        else
        {
            // Receiver to Sender (method argument)
            if (StreamingCache.StreamingRequestHandlers.TryGetValue(new(message.Routing.RequestId, message.ArgumentIndex), out var handler))
            {
                var response = await handler.Invoke(message.StreamId, message.Cancelled, ct);
                try
                {
                    await Handle_FabricStreamingResponse_FromClientAsync(response.Response, ct);
                }
                finally
                {
                    response.Response.Dispose();
                }
                if (response.Action != null)
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await response.Action.Invoke();
                        }
                        catch (Exception ex)
                        {
                            Logger.LogError(ex, "Received_StreamingRequest_FromServerAsync");
                        }
                    });
                }
            }
            else
            {
                await Handle_FabricStreamingResponse_FromClientAsync(
                    new StreamingResponseDto(
                        message.Routing,
                        message.ArgumentIndex,
                        message.StreamId,
                        true,
                        false,
                        message.Routing.ThrowIfNoReceiver ? new ExceptionDto("No StreamingRequestHandlers found", null, null) : null,
                        PooledBuffer.Empty),
                    ct);
            }
        }
    }
    private async Task Receive_StreamingResponse_FromFabricAsync(StreamingResponseDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_StreamingResponse_FromFabricAsync({RequestId}, {ServiceId}, {MethodId}, {index})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId, message.ArgumentIndex);

        if (Timeouts.TryGetValue(message.Routing.RequestId, out var timeout2))
            timeout2.CancelAfter(message.Routing.Timeout);
        var ct = timeout2?.Token ?? connectionLifecycleCt;

        if (message.ArgumentIndex < 0)
        {
            var key = new RequestArgumentIndexStreamDto(message.Routing.RequestId, message.ArgumentIndex, message.StreamId);
            if (StreamingCache.StreamingResponseHandlers.TryGetValue(key, out var responseHandler))
            {
                responseHandler.Invoke(new StreamingHandler(message.IsCompleted, message.IsCancelled, message.Exception, message.BinaryData));
            }
            else
            {
                message.Dispose();
            }
        }
        else
        {
            using (message)
            {
                // Routeren naar client(s)
                foreach (var serviceSubscription in ServiceSubscriptions.GetServiceSubscriptions(message.Routing))
                {
                    ct.ThrowIfCancellationRequested();
                    if (message.Routing.IsAuthenticated && serviceSubscription.IsAuthenticated == false ||
                        message.Routing.IsNotAuthenticated && serviceSubscription.IsAuthenticated == true)
                        continue;

                    await serviceSubscription.Connection.Send_FabricStreamingResponse_ToClientAsync(message, ct);
                }
            }
        }
    }

    #endregion

    #region Receiver ServerConnection

    public async Task Handle_FabricSendRequestDone_FromClientAsync(SendRequestDoneDto message, CancellationToken connectionLifecycleCt)
    {
        if (BackplaneFactory == null && PendingSendRequestDones.TryRemove(message.Routing.RequestId, out var completion))
        {
            // Ik heb er hard over na gedacht en deze moet dus blijven. Als er geen fabric wordt gebruikt, blijven
            // we gewoon de fabric callbacks naar de fabricclient gebruiken, deze worden in de PendingClientSendRequests
            // opgeslagen, dus dit is geen foute.
            if (message.Cancelled)
                completion.SetCanceled(connectionLifecycleCt);
            else if (message.Exception != null)
                completion.SetException(new RemoteException(message.Exception));
            else
                completion.SetResult(message);
            return;
        }
        if (!UseFabric)
        {
            // Gekke situatie, maar laat maar staan, deze is een fallback voor die hierboven staat.
            // Beetje onmogelijke situatie, maar omdat we 2 timeout lijsten hebben.
            Receive_SendRequestDone_FromFabricAsync(message, connectionLifecycleCt);
            return;
        }
        await Sender.Send_SendRequestDone_ToFabricAsync(message, connectionLifecycleCt);
    }

    public async Task Handle_FabricInvokeRequestAck_FromClientAsync(InvokeRequestAckDto message, CancellationToken connectionLifecycleCt)
    {
        if (BackplaneFactory == null && PendingInvokeRequestAcks.TryRemove(message.Routing.RequestId, out var completion))
        {
            // Ik heb er hard over na gedacht en deze moet dus blijven. Als er geen fabric wordt gebruikt, blijven
            // we gewoon de fabric callbacks naar de client gebruiken, deze worden in de PendingClientSendRequests
            // opgeslagen, dus dit is geen foute.
            if (message.Cancelled)
                completion.SetCanceled(connectionLifecycleCt);
            else if (message.Exception != null)
                completion.SetException(new RemoteException(message.Exception));
            else
                completion.SetResult(message);
            return;
        }
        if (!UseFabric)
        {
            // gekke situatie, maar laat maar staan, deze is een fallback voor die hierboven staat. Beetje onmogelijke situatie.
            Receive_InvokeRequestAck_FromFabricAsync(message, connectionLifecycleCt);
            return;
        }
        await Sender.Send_InvokeRequestAck_ToFabricAsync(message, connectionLifecycleCt);
    }
    public async Task Handle_FabricInvokeRequestDone_FromClientAsync(InvokeRequestDoneDto message, CancellationToken ct)
    {
        if (BackplaneFactory == null && PendingInvokeRequestDones.TryRemove(message.Routing.RequestId, out var completion))
        {
            if (message.Cancelled)
                completion.SetCanceled(ct);
            else if (message.Exception != null)
                completion.SetException(new RemoteException(message.Exception));
            else
                completion.SetResult(message);
            return;
        }
        if (!UseFabric)
        {
            Receive_InvokeRequestDone_FromFabricAsync(message, ct);
            return;
        }
        await Sender.Send_InvokeRequestDone_ToFabricAsync(message, ct);
    }

    public async Task Handle_FabricStreamingRequest_FromClientAsync(StreamingRequestDto message, CancellationToken ct)
    {
        if (Timeouts.TryGetValue(message.Routing.RequestId, out var timeout2))
            timeout2.CancelAfter(message.Routing.Timeout);

        if (UseFabric)
        {
            await Sender.Send_StreamingRequest_ToFabricAsync(message, ct);
        }
        else
        {
            await Receive_StreamingRequest_FromFabricAsync(message, ct);
        }
    }
    public async Task Handle_FabricStreamingResponse_FromClientAsync(StreamingResponseDto message, CancellationToken ct)
    {
        if (UseFabric)
        {
            using (message)
            {
                await Sender.Send_StreamingResponse_ToFabricAsync(message, ct);
            }
        }
        else
        {
            await Receive_StreamingResponse_FromFabricAsync(message, ct);
        }
    }

    public async Task<AsyncEnumerableRegistrationResponse?> Handle_StreamingRequest_FromClientAsync(StreamingRequestClientDto message, CancellationToken ct)
    {
        if (Timeouts.TryGetValue(message.Routing.RequestId, out var timeout2))
            timeout2.CancelAfter(message.Routing.Timeout);

        if (StreamingCache.StreamingRequestHandlers.TryGetValue(new(message.Routing.RequestId, message.ArgumentIndex), out var handler))
        {
            var response = await handler.Invoke(message.StreamId, message.Cancelled, ct);
            return response;
        }
        return null;
    }
    public void Handle_StreamingResponse_FromClientAsync(StreamingResponseClientDto message, CancellationToken ct)
    {
        if (Timeouts.TryGetValue(message.Routing.RequestId, out var timeout2))
            timeout2.CancelAfter(message.Routing.Timeout);

        if (StreamingCache.StreamingResponseHandlers.TryGetValue(new(message.Routing.RequestId, message.ArgumentIndex, message.StreamId), out var responseHandler))
            responseHandler.Invoke(new StreamingHandler(message.IsCompleted, message.IsCancelled, message.Exception, message.BinaryData));
        else
            message.Dispose();
    }

    //public async Task Handle_Log(LogDto log, CancellationToken connectionLifecycleCt)
    //{
    //    await Sender.Send_Log_ToFabricAsync(log, connectionLifecycleCt);
    //}

    public RemoteAsyncEnumerable<PooledBuffer> RegisterRemoteAsyncEnumerableArgumentByte_ToClient(IServiceSubscription sseServiceSubscription, RoutingDto routing, int argumentIndex, CancellationTokenSourceDispose timeoutCts)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace(
                "RegisterRemoteAsyncEnumerableArgumentByte({serviceId}, {methodId}, {requestId})",
                routing.ServiceId, routing.MethodId, routing.RequestId);

        return new RemoteAsyncEnumerable<PooledBuffer>(
            timeoutCts: timeoutCts,
            construct: (streamId, enumerator, ct) =>
            {
                var key = new RequestArgumentIndexStreamDto(routing.RequestId, argumentIndex, streamId);
                StreamingCache.StreamingResponseHandlers.TryAdd(key, message =>
                {
                    if (message.IsCancelled)
                    {
                        message.Dispose();
                        enumerator.Complete(new TaskCanceledException(message.Exception?.Message));
                        return;
                    }

                    if (message.Exception != null)
                    {
                        message.Dispose();
                        enumerator.Complete(new RemoteException(message.Exception));
                        return;
                    }

                    if (message.IsCompleted)
                    {
                        message.Dispose();
                        enumerator.Complete();
                        return;
                    }

                    enumerator.Push(message.BinaryData);
                });
            },

            requestNext: (streamId, enumerator, ct) =>
            {
                return sseServiceSubscription.Connection.Send_StreamingRequest_ToClientAsync(
                    new StreamingRequestDto(
                        routing,
                        argumentIndex,
                        streamId,
                        false),
                    ct);
            },

            cancelled: (streamId, enumerator) =>
            {
                return sseServiceSubscription.Connection.Send_StreamingRequest_ToClientAsync(
                    new StreamingRequestDto(
                        routing,
                        argumentIndex,
                        streamId,
                        true),
                    default);
            },

            dispose: streamId =>
            {
                var key = new RequestArgumentIndexStreamDto(routing.RequestId, argumentIndex, streamId);
                StreamingCache.StreamingResponseHandlers.TryRemove(key, out _);
            });
    }


    #endregion

    #region Call's vanuit gegenereerde code

    public void RegisterTimeout(RoutingDto routing, CancellationTokenSourceDispose cts)
    {
        if (Timeouts.TryAdd(routing.RequestId, cts) == false)
            Logger.LogError("cache");
    }
    public void UnRegisterTimeout(RoutingDto routing, CancellationTokenSourceDispose cts)
    {
        Timeouts.TryRemove(routing.RequestId, out _);
    }

    public void RegisterAsyncEnumerableArgument<T>(RoutingDto routing, int argumentIndex, IAsyncEnumerable<T> source, Func<T, PooledBuffer> serializer, CancellationTokenSourceDispose timeoutCts)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} RegisterAsyncEnumerableArgument({serviceId}, {methodId}, {requestId}, {argumentIndex})", DateTime.Now.ToString("HH:mm:ss.fff"), routing.ServiceId, routing.MethodId, routing.RequestId, argumentIndex);

        if (StreamingCache.StreamingRequestHandlers.TryAdd(
            new(routing.RequestId, argumentIndex),
            new AsyncEnumerableRegistration<T>(
                async (activeStreams, streamId, cancelled, ct) =>
                {
                    var stream = activeStreams.GetOrAdd(
                        streamId,
                        _ =>
                        {
                            var cts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token);
                            return new AsyncEnumerableRegistrationInstance<T>(
                                source.GetAsyncEnumerator(cts.Token),
                                new SemaphoreSlim(1, 1),
                                cts);
                        });

                    var entered = false;
                    async Task Cleanup()
                    {
                        stream.TryRemoveFrom(activeStreams, streamId);
                        await stream.DisposeAsync(entered);
                    }

                    stream.CancellationCleanup.Register(async () =>
                    {
                        await stream.DisposeAsync();
                        stream.TryRemoveFrom(activeStreams, streamId);
                    }, ex => Logger.LogWarning(ex, "Asynchronous stream cleanup failed"));

                    try
                    {
                        await stream.gate.WaitAsync(ct);
                        entered = true;

                        var hasNext = !cancelled && !stream.IsDisposed && await stream.enumerator.MoveNextAsync(ct);
                        var response = new StreamingResponseDto(
                            routing,
                            argumentIndex,
                            streamId,
                            !hasNext,
                            cancelled,
                            null,
                            hasNext ? serializer(stream.enumerator.Current) : PooledBuffer.Empty);

                        if (!hasNext)
                            await Cleanup();

                        return new AsyncEnumerableRegistrationResponse(response, null);
                    }
                    catch (OperationCanceledException ex) when (
                        ct.IsCancellationRequested ||
                        timeoutCts.IsCancellationRequested)
                    {
                        Logger.LogError(ex, "RegisterAsyncEnumerableArgument Cancelled");

                        await Cleanup();
                        return new AsyncEnumerableRegistrationResponse(
                            new StreamingResponseDto(
                            routing,
                            argumentIndex,
                            streamId,
                            true,
                            true,
                            new ExceptionDto(ex),
                            PooledBuffer.Empty), null);
                    }
                    catch (Exception ex)
                    {
                        Logger.LogError(ex, "RegisterAsyncEnumerableArgument Exception");

                        await Cleanup();
                        return new AsyncEnumerableRegistrationResponse(
                            new StreamingResponseDto(
                            routing,
                            argumentIndex,
                            streamId,
                            true,
                            false,
                            new ExceptionDto(ex),
                            PooledBuffer.Empty), null);
                    }
                    finally
                    {
                        if (entered)
                            stream.gate.Release();
                    }
                })) == false)
            throw new NotImplementedException();
    }
    public async Task UnRegisterAsyncEnumerableArgument(RoutingDto routing, int argumentIndex)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} UnRegisterAsyncEnumerableArgument({serviceId}, {methodId}, {requestId})", DateTime.Now.ToString("HH:mm:ss.fff"), routing.ServiceId, routing.MethodId, routing.RequestId);

        if (StreamingCache.StreamingRequestHandlers.TryRemove(new(routing.RequestId, argumentIndex), out var registration))
            await registration.DisposeAsync();
    }

    public RemoteAsyncEnumerable<PooledBuffer> RegisterRemoteAsyncEnumerableArgumentByte(RoutingDto routing, int argumentIndex, CancellationTokenSourceDispose timeoutCts)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace(
                "RegisterRemoteAsyncEnumerableArgumentByte({serviceId}, {methodId}, {requestId})",
                routing.ServiceId, routing.MethodId, routing.RequestId);

        return new RemoteAsyncEnumerable<PooledBuffer>(
            timeoutCts: timeoutCts,
            construct: (streamId, enumerator, ct) =>
            {
                var key = new RequestArgumentIndexStreamDto(routing.RequestId, argumentIndex, streamId);
                if (StreamingCache.StreamingResponseHandlers.TryAdd(key, message =>
                {
                    if (message.IsCancelled)
                    {
                        message.Dispose();
                        enumerator.Complete(new TaskCanceledException(message.Exception?.Message));
                        return;
                    }

                    if (message.Exception != null)
                    {
                        message.Dispose();
                        enumerator.Complete(new RemoteException(message.Exception));
                        return;
                    }

                    if (message.IsCompleted)
                    {
                        message.Dispose();
                        enumerator.Complete();
                        return;
                    }

                    enumerator.Push(message.BinaryData);
                }) == false)
                {
                    Logger.LogError("Cannot add completion");
                    return;
                }
            },

            requestNext: (streamId, enumerator, ct) =>
            {
                return Send_StreamingRequest_ResponseEnumerable_ToFabricAsync(
                    new StreamingRequestDto(
                        routing,
                        argumentIndex,
                        streamId,
                        false),
                    ct);
            },

            cancelled: (streamId, enumerator) =>
            {
                return Send_StreamingRequest_ResponseEnumerable_ToFabricAsync(
                    new StreamingRequestDto(
                        routing,
                        argumentIndex,
                        streamId,
                        true),
                    default);

            },

            dispose: streamId =>
            {
                var key = new RequestArgumentIndexStreamDto(routing.RequestId, argumentIndex, streamId);
                StreamingCache.StreamingResponseHandlers.TryRemove(key, out _);
            });
    }

    private async Task Send_StreamingRequest_ResponseEnumerable_ToFabricAsync(StreamingRequestDto message, CancellationToken ct)
    {
        if (UseFabric)
        {
            await Sender.Send_StreamingRequest_ToFabricAsync(message, ct);
        }
        else
        {
            await Receive_StreamingRequest_FromFabricAsync(message, ct);
        }
    }

    public Task SendFireAndForgetAsync(RoutingDto routing, PooledBuffer data, CancellationToken ct)
    {
        if (LifeCycleCt == null)
            throw new Exception("FabricClient not initilazed");

        var request = new SendRequestDto(routing, data);

        if (UseFabric == false)
        {
            return Handle_SendFireAndForget_ToClient_Async(request, ct);
        }

        return Handle_SendFireAndForget_ToFabric_Async(request, ct);
    }
    private async Task Handle_SendFireAndForget_ToFabric_Async(SendRequestDto request, CancellationToken ct)
    {
        try
        {
            await Sender.Send_SendAndForgetRequest_ToFabricAsync(request, ct);
        }
        catch (OperationCanceledException)
        {
            Logger.LogWarning("FireAndForget chunk afgebroken vanwege time-out.");
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Fout opgevangen in FireAndForget streaming bus-call");
            throw;
        }
    }
    private async Task Handle_SendFireAndForget_ToClient_Async(SendRequestDto request, CancellationToken ct)
    {
        var sessions = ServiceSubscriptions.GetServiceSubscriptions(request.Routing).GroupBy(a => a.SessionId).Select(a => a.First());

        foreach (var serviceSubscription in sessions)
        {
            ct.ThrowIfCancellationRequested();
            // GEEN StreamingCache.PendingFabricSendRequests meer!
            // Schiet hem direct de netwerkqueue in (EnqueueAsync onder water)
            await serviceSubscription.Connection.Send_FabricSendAndForgetRequest_ToClientAsync(request, ct);
        }
    }

    public Task SendAsync(RoutingDto routing, PooledBuffer data, CancellationTokenSourceDispose timeoutCts)
    {
        //if (Logger.IsEnabled(LogLevel.Trace))
        //    Logger.LogTrace("{now} SendAsync({serviceId}, {methodId}, {requestId})", DateTime.Now.ToString("HH:mm:ss.fff"), routing.ServiceId, routing.MethodId, routing.RequestId);

        var request = new SendRequestDto(
            routing,
            data);

        if (UseFabric == false)
        {
            return Handle_SendRequest_ToClient_Async(request, timeoutCts);
        }

        return Handle_SendRequest_ToFabric_Async(request, timeoutCts);
    }
    private async Task Handle_SendRequest_ToFabric_Async(SendRequestDto request, CancellationTokenSourceDispose timeoutCts)
    {
        var ct = timeoutCts.Token;
        var completion = new TaskCompletionSource<SendRequestDoneDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (PendingSendRequestDones.TryAdd(request.Routing.RequestId, completion) == false)
        {
            Logger.LogError("Cannot add cache");
            return;
        }

        try
        {
            await Sender.Send_SendRequest_ToFabricAsync(request, ct);

            timeoutCts.Register(async () =>
            {
                try
                {
                    await Sender.Send_SendRequestCancelled_ToFabricAsync(new(request.Routing, "Task is cancelled"), CancellationToken.None);
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "Handle_SendRequest_ToFabric_Async");
                }
            });

            var done = await completion.Task.WaitAsync(request.Routing.Timeout, ct);
            return;
        }
        catch (OperationCanceledException)
        {
            Logger.LogWarning("FireAndForget chunk afgebroken vanwege time-out (30s).");
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Fout opgevangen in FireAndForget streaming bus-call");
            throw;
        }
        finally
        {
            PendingSendRequestDones.TryRemove(request.Routing.RequestId, out _);
        }
    }
    private async Task Handle_SendRequest_ToClient_Async(SendRequestDto request, CancellationTokenSourceDispose timeoutCts)
    {
        var ct = timeoutCts.Token;
        var sessions = ServiceSubscriptions.GetServiceSubscriptions(request.Routing).GroupBy(a => a.SessionId).Select(a => a.First());

        foreach (var serviceSubscription in sessions)
        {
            timeoutCts.ThrowIfCancellationRequested();
            var completion = new TaskCompletionSource<SendRequestDoneDto>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (PendingSendRequestDones.TryAdd(request.Routing.RequestId, completion) == false)
            {
                Logger.LogError("Cannot add completion");
                return;
            }

            await serviceSubscription.Connection.Send_FabricSendRequest_ToClientAsync(request, ct);

            timeoutCts.Register(async () =>
            {
                try
                {
                    await serviceSubscription.Connection.Send_FabricSendRequestCancelled_ToClientAsync(new(request.Routing, "Task is cancelled"), CancellationToken.None);
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "Handle_SendRequest_ToClient_Async");
                }
            });

            try
            {
                var done = await completion.Task.WaitAsync(request.Routing.Timeout, ct);
                return;
            }
            finally
            {
                PendingSendRequestDones.TryRemove(request.Routing.RequestId, out _);
            }
        }
    }

    public IAsyncEnumerable<PooledBuffer> InvokeAsync(RoutingDto routing, PooledBuffer data, CancellationTokenSourceDispose timeoutCts)
    {
        var request = new InvokeRequestDto(
            routing,
            data);
        if (UseFabric == false)
        {
            return Handle_FabricInvokeRequest_ToClientAsync(request, timeoutCts);
        }
        return Handle_FabricInvokeRequest_ToFabricAsync(request, timeoutCts);
    }
    private async IAsyncEnumerable<PooledBuffer> Handle_FabricInvokeRequest_ToFabricAsync(InvokeRequestDto request, CancellationTokenSourceDispose timeoutCts)
    {
        var ct = timeoutCts.Token;
        var completion = new TaskCompletionSource<InvokeRequestAckDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (PendingInvokeRequestAcks.TryAdd(request.Routing.RequestId, completion) == false)
        {
            Logger.LogError("Cannot add completion");
            yield break;
        }

        var completion2 = new TaskCompletionSource<InvokeRequestDoneDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (PendingInvokeRequestDones.TryAdd(request.Routing.RequestId, completion2) == false)
        {
            Logger.LogError("Cannot add completion");
            yield break;
        }

        try
        {
            await Sender.Send_InvokeRequest_ToFabricAsync(request, ct);
            request.Dispose();

            timeoutCts.Register(async () =>
            {
                try
                {
                    await Sender.Send_InvokeRequestCancelled_ToFabricAsync(new(request.Routing, "Task is cancelled"), CancellationToken.None);
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "Handle_FabricInvokeRequest_ToFabricAsync register");
                }
            });

            var response = await completion.Task.WaitAsync(request.Routing.Timeout, ct);

            if (response.EnumeratorCreated == false)
                yield break;

            timeoutCts.CancelAfter(request.Routing.Timeout);

            var enumerable = RegisterRemoteAsyncEnumerableArgumentByte(request.Routing, -1, timeoutCts);
            await foreach (var item in enumerable.WithCancellation(ct))
            {
                if (timeoutCts.Token.IsCancellationRequested)
                    break;

                timeoutCts.CancelAfter(request.Routing.Timeout);

                yield return item;
            }

            var response2 = await completion2.Task.WaitAsync(request.Routing.Timeout, ct);
        }
        finally
        {
            PendingInvokeRequestAcks.TryRemove(request.Routing.RequestId, out _);
            PendingInvokeRequestDones.TryRemove(request.Routing.RequestId, out _);
        }
    }
    private async IAsyncEnumerable<PooledBuffer> Handle_FabricInvokeRequest_ToClientAsync(InvokeRequestDto request, CancellationTokenSourceDispose timeoutCts)
    {
        var ct = timeoutCts.Token;
        var sseServiceSubscriptions = ServiceSubscriptions.GetServiceSubscriptions(request.Routing);
        foreach (var sseServiceSubscription in sseServiceSubscriptions)
        {
            ct.ThrowIfCancellationRequested();
            var completion = new TaskCompletionSource<InvokeRequestAckDto>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (PendingInvokeRequestAcks.TryAdd(request.Routing.RequestId, completion) == false)
            {
                Logger.LogError("Cannot add completion");
                continue;
            }
            var completion2 = new TaskCompletionSource<InvokeRequestDoneDto>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (PendingInvokeRequestDones.TryAdd(request.Routing.RequestId, completion2) == false)
            {
                Logger.LogError("Cannot add completion");
                continue;
            }

            await sseServiceSubscription.Connection.Send_FabricInvokeRequest_ToClientAsync(request, ct);

            timeoutCts.Register(async () =>
            {
                try
                {
                    await sseServiceSubscription.Connection.Send_FabricInvokeRequestCancelled_ToClientAsync(new(request.Routing, "Task is cancelled"), CancellationToken.None);
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "Handle_FabricInvokeRequest_ToClientAsync register");
                }
            });

            try
            {
                var response = await completion.Task.WaitAsync(request.Routing.Timeout, ct);
                var enumerable = RegisterRemoteAsyncEnumerableArgumentByte_ToClient(sseServiceSubscription, request.Routing, -1, timeoutCts);
                await foreach (var item in enumerable.WithCancellation(ct))
                {
                    yield return item;
                }

                var response2 = await completion2.Task.WaitAsync(request.Routing.Timeout, ct);
            }
            finally
            {
                PendingInvokeRequestAcks.TryRemove(request.Routing.RequestId, out _);
                PendingInvokeRequestDones.TryRemove(request.Routing.RequestId, out _);
            }
        }
    }

    #endregion

    #region Helpers


    #endregion

    public async ValueTask DisposeAsync()
    {
        if (Logger.IsEnabled(LogLevel.Information))
        {
            Logger.LogInformation(
                "Closing FabricClient {Id}",
                FabricConnectionId);
        }
        await DisconnectAsync();
        if (ConnectedCts != null)
        {
            await ConnectedCts.CancelAsync();
            ConnectedCts.Dispose();
        }
    }
}