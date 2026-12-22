using gAPI.Core.Dtos;
using gAPI.Core.Enums;
using gAPI.Core.Helpers;
using gAPI.Core.Ids;
using gAPI.Core.Interfaces;
using gAPI.Core.Serializers;
using gAPI.Core.Server.Collections;
using gAPI.Core.Server.Config;
using gAPI.Core.Server.Fabric;
using gAPI.Core.Server.Helpers;
using gAPI.Core.Server.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using static Microsoft.EntityFrameworkCore.DbLoggerCategory.Database;

namespace gAPI.Core.Server.Wss;

public abstract class WssServerConnection : IServerConnection
{
    readonly ILoggerFactory LoggerFactory;
    readonly ILogger<WssServerConnection> Logger;

    readonly IServerAuthenticationService AuthenticationService;
    readonly FabricClient FabricClient;
    readonly WssServerConnectionSender Sender;
    readonly ServerConnectionCollection Connections; // Doet niet veel anders dan id's
    readonly ServiceSubscriptionCollection ServiceSubscriptions; // Voor alle service subscriptions

    readonly ConcurrentDictionary<RequestId, CancellationTokenSourceDispose> WssReceivedTimeouts = [];
    readonly ConcurrentDictionary<RequestArgumentIndexStreamDto, (RoutingDto Routing, bool ViaFabric)> PendingClientStreams = [];
    int disconnecting;

    readonly StreamingCache StreamingCache;
    readonly byte[] ReceiveBuffer;

    public ServerConfig Config { get; }
    public ClientConnectionId ClientConnectionId { get; }
    public FabricManagerId FabricManagerId => FabricClient.FabricManagerId;
    public FabricConnectionId FabricConnectionId => FabricClient.FabricConnectionId;

    public Stopwatch Stopwatch { get; }
    public string Id => ClientConnectionId.Value.ToString();

    public WssServerConnection(
        ServerConfig serverConfig,
        IServerAuthenticationService authenticationService,
        ServiceSubscriptionCollection serviceSubscriptions,
        ServerConnectionCollection connections,
        StreamingCache requestCache,
        FabricClient fabricClient,
        ILoggerFactory loggerFactory)
    {
        Logger = loggerFactory.CreateLogger<WssServerConnection>();
        Config = serverConfig;
        AuthenticationService = authenticationService;
        ServiceSubscriptions = serviceSubscriptions;
        StreamingCache = requestCache;
        Connections = connections;
        FabricClient = fabricClient;
        LoggerFactory = loggerFactory;
        //ConnectedServiceSubscriptions = [];
        ReceiveBuffer = new byte[serverConfig.MaxPackageSize ?? 512 * 1024];

        ClientConnectionId = connections.Add(this);
        Sender = new WssServerConnectionSender(this, loggerFactory);
        Stopwatch = Stopwatch.StartNew();
    }

    public async Task RunAsync(
        WebSocket socket,
        PathString path,
        QueryString queryString,
        IPAddress? ipAddress,
        string sessionId,
        string? cookieData,
        CancellationToken ct)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now}: RunAsync({sessionId})", DateTime.Now.ToString("HH:mm:ss.fff"), sessionId);

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

            var senderTask = Task.Run(async () => { await Sender.SendKernel(socket, cts); });
            var receiverTask = Task.Run(async () => { await ReceiverKernel(socket, path, queryString, ipAddress, sessionId, cookieData, cts); });

            await Task.WhenAny(senderTask, receiverTask);
            var cancelStreams = CancelClientStreamsAsync();
            cts.Cancel();
            await Task.WhenAll(senderTask, receiverTask, cancelStreams);
        }
        catch (TaskCanceledException ex)
        {
            Logger.LogError(ex, "Connection closed");
            // client disconnect of timeout — gewoon negeren
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Unexpected error in WssServerConnection");
            throw;
        }
        finally
        {
            await DisposeAsync();
        }
    }

    #region Receiver

    private async Task ReceiverKernel(
        WebSocket socket,
        PathString path,
        QueryString queryString,
        IPAddress? ipAddress,
        string sessionId,
        string? cookieData,
        CancellationTokenSource cts)
    {
        var ct = cts.Token;

        try
        {
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                int totalBytes = 0;
                WebSocketReceiveResult result;

                do
                {
                    result = await socket.ReceiveAsync(
                        new ArraySegment<byte>(ReceiveBuffer, totalBytes, ReceiveBuffer.Length - totalBytes),
                        ct);

                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        var cancelStreams = CancelClientStreamsAsync();
                        try
                        {
                            using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Closing", closeTimeout.Token);
                        }
                        finally
                        {
                            cts.Cancel();
                            await cancelStreams;
                        }
                        return;
                    }

                    totalBytes += result.Count;

                } while (!result.EndOfMessage);

                EnqueueReceive(totalBytes);

                // 🎯 Direct span gebruiken
                var span = new ReadOnlySpan<byte>(ReceiveBuffer, 0, totalBytes);
                int offset = 0;

                var messageType = span.ReadWssClientToServerMessageEnum(ref offset);

                if (Logger.IsEnabled(LogLevel.Trace))
                    Logger.LogTrace("{now}: ReceiverKernel({messageType})", DateTime.Now.ToString("HH:mm:ss.fff"), messageType);

                try
                {
                    switch (messageType)
                    {
                        case WssClientToServerMessageEnum.Initialize:
                            var initialize = span.ReadInitializeDto(ref offset, Config.MaxPackageSize ?? 512 * 1024);
                            await Receive_Initialize_FromClientAsync(path, queryString, ipAddress, sessionId, cookieData, initialize, ct);
                            break;

                        case WssClientToServerMessageEnum.Subscribe:
                            var subscribe = span.ReadSubscribeDto(ref offset, Config.MaxPackageSize ?? 512 * 1024);
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    await Receive_Subscribe_FromClientAsync(subscribe, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_Subscribe_FromClientAsync({message})", subscribe);
                                }
                            }, ct);
                            break;

                        case WssClientToServerMessageEnum.Unsubscribe:
                            var unsubscribe = span.ReadUnsubscribeDto(ref offset, Config.MaxPackageSize ?? 512 * 1024);
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    await Receive_Unsubscribe_FromClientAsync(unsubscribe, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_Unsubscribe_FromClientAsync({message})", unsubscribe);
                                }
                            }, ct);
                            break;

                        case WssClientToServerMessageEnum.SendAndForgetRequest:
                            var sendAndForgetRequest = span.ReadSendRequestClientDto(ref offset, Config.MaxPackageSize ?? 512 * 1024);
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    await Receive_SendAndForgetRequest_FromClientAsync(sendAndForgetRequest, ct);
                                }
                                catch (Exception ex)
                                {
                                    if (ex is not OperationCanceledException) FabricClient.ApiTraffic.RecordWssFailure();
                                    Logger.LogError(ex, "Receive_SendRequest_FromClientAsync({message})", sendAndForgetRequest);
                                }
                            }, ct);
                            break;

                        case WssClientToServerMessageEnum.SendRequest:
                            var sendRequest = span.ReadSendRequestClientDto(ref offset, Config.MaxPackageSize ?? 512 * 1024);
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    await Receive_SendRequest_FromClientAsync(sendRequest, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_SendRequest_FromClientAsync({message})", sendRequest);
                                }
                            }, ct);
                            break;
                        case WssClientToServerMessageEnum.SendRequestCancelled:
                            var sendRequestCancelled = span.ReadSendRequestCancelledClientDto(ref offset, Config.MaxPackageSize ?? 512 * 1024);
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    await Receive_SendRequestCancelled_FromClientAsync(sendRequestCancelled, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_SendRequestCancelled_FromClientAsync({message})", sendRequestCancelled);
                                }
                            }, ct);
                            break;
                        case WssClientToServerMessageEnum.FabricSendRequestDone:
                            var fabricSendRequestDone = span.ReadSendRequestDoneClientDto(ref offset, Config.MaxPackageSize ?? 512 * 1024);
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    await Receive_FabricSendRequestDone_FromClientAsync(fabricSendRequestDone, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_FabricSendRequestDone_FromClientAsync({message})", fabricSendRequestDone);
                                }
                            }, ct);
                            break;

                        case WssClientToServerMessageEnum.InvokeRequest:
                            var invokeRequest = span.ReadInvokeRequestClientDto(ref offset, Config.MaxPackageSize ?? 512 * 1024);
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    await Receive_InvokeRequest_FromClientAsync(invokeRequest, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_InvokeRequest_FromClientAsync({message})", invokeRequest);
                                }
                            }, ct);
                            break;
                        case WssClientToServerMessageEnum.InvokeRequestCancelled:
                            var invokeRequestCancelled = span.ReadInvokeRequestCancelledClientDto(ref offset, Config.MaxPackageSize ?? 512 * 1024);
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    await Receive_InvokeRequestCancelled_FromClientAsync(invokeRequestCancelled, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_InvokeRequest_FromClientAsync({message})", invokeRequestCancelled);
                                }
                            }, ct);
                            break;
                        case WssClientToServerMessageEnum.FabricInvokeRequestAck:
                            var fabricInvokeRequestAck = span.ReadInvokeRequestAckClientDto(ref offset, Config.MaxPackageSize ?? 512 * 1024);
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    await Receive_FabricInvokeRequestAck_FromClientAsync(fabricInvokeRequestAck, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_FabricInvokeRequestAck_FromClientAsync({message})", fabricInvokeRequestAck);
                                }
                            }, ct);
                            break;
                        case WssClientToServerMessageEnum.FabricInvokeRequestDone:
                            var fabricInvokeRequestDone = span.ReadInvokeRequestDoneClientDto(ref offset, Config.MaxPackageSize ?? 512 * 1024);
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    await Receive_FabricInvokeRequestDone_FromClientAsync(fabricInvokeRequestDone, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_FabricInvokeRequestDone_FromClientAsync({message})", fabricInvokeRequestDone);
                                }
                            }, ct);
                            break;

                        case WssClientToServerMessageEnum.StreamingRequest:
                            var argumentRequest = span.ReadStreamingRequestClientDto(ref offset, Config.MaxPackageSize ?? 512 * 1024);
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    await Receive_StreamingRequest_FromClientAsync(argumentRequest, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_StreamingRequest_FromClientAsync({message})", argumentRequest);
                                }
                            }, ct);
                            break;
                        case WssClientToServerMessageEnum.StreamingResponse:
                            var argumentResponse = span.ReadStreamingResponseClientDto(ref offset, Config.MaxPackageSize ?? 512 * 1024);
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    await Receive_StreamingResponse_FromClientAsync(argumentResponse, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_StreamingResponse_FromClientAsync({message})", argumentResponse);
                                }
                            }, ct);
                            break;

                        case WssClientToServerMessageEnum.FabricStreamingRequest:
                            var fabricArgumentRequest = span.ReadStreamingRequestClientDto(ref offset, Config.MaxPackageSize ?? 512 * 1024);
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    await Receive_FabricStreamingRequest_FromClientAsync(fabricArgumentRequest, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_FabricStreamingRequest_FromClientAsync({message})", fabricArgumentRequest);
                                }
                            }, ct);
                            break;
                        case WssClientToServerMessageEnum.FabricStreamingResponse:
                            var fabricArgumentResponse = span.ReadStreamingResponseClientDto(ref offset, Config.MaxPackageSize ?? 512 * 1024);
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    await Receive_FabricStreamingResponse_FromClientAsync(fabricArgumentResponse, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_FabricStreamingResponse_FromClientAsync({message})", fabricArgumentResponse);
                                }
                            }, ct);
                            break;

                        //case WssClientToServerMessageEnum.Log:
                        //    var log = span.ReadLogDto(ref offset, Config.MaxPackageSize ?? 512 * 1024);
                        //    _ = Task.Run(async () =>
                        //    {
                        //        try
                        //        {
                        //            await Receive_Log_FromClientAsync(log, ct);
                        //        }
                        //        catch // niet loggen
                        //        {
                        //        }
                        //    }, ct);
                        //    break;
                        case WssClientToServerMessageEnum.Ping:
                            await Sender.Send_Pong_ToClientAsync(ct);
                            break;
                    }
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "Error processing message of type {messageType} from client {ConnectionId}", messageType, ClientConnectionId);
                }
            }
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            Logger.LogDebug(ex, "WebSocket receive stopped during connection shutdown");
        }
        catch (WebSocketException ex) when (Config.QuietPrematureWebSocketClose &&
            ex.WebSocketErrorCode == WebSocketError.ConnectionClosedPrematurely)
        {
            // The load harness aborts its sockets after measuring. It counts any dropped connection separately.
            Logger.LogDebug(ex, "WebSocket disconnected without a close handshake");
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "ReceiverKernel");
        }
    }

    private async Task Receive_Initialize_FromClientAsync(PathString path, QueryString queryString, IPAddress? ipAddress, string sessionId, string? cookieData, InitializeDto initialize, CancellationToken ct)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now}: Receive_Initialize_FromClientAsync({sessionId})", DateTime.Now.ToString("HH:mm:ss.fff"), sessionId);

        await AuthenticationService.InitializeAsync(path, queryString, ipAddress, cookieData, sessionId, initialize.StateData, ct, initialize.ClientPath, null);
    }

    private async Task Receive_Subscribe_FromClientAsync(SubscribeDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_Subscribe_FromClientAsync({serviceId}, {sessionId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.ServiceId, message.SessionId);

        //var completion = new TaskCompletionSource<SubscribeAckDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        //if (SubscribeTcss.TryAdd(message.ServiceSubscriptionId, completion) == false)
        //{
        //    Logger.LogError("Cannot add completion");
        //    return;
        //}

        //try
        //{
        var serviceSubscription = new WssServiceSubscription(
            this,
            LoggerFactory,
            FabricClient,
            ClientConnectionId,
            message.ServiceSubscriptionId,
            message.ServiceId,
            AuthenticationService.UserId,
            AuthenticationService.SessionId);
        ServiceSubscriptions.Add(serviceSubscription);
        await FabricClient.SubscribeAsync(serviceSubscription, connectionLifecycleCt);

        //var ack = await completion.Task.WaitAsync(connectionLifecycleCt);

        // wordt gedaan in WssServiceSubscription
        //var connections = ConnectedServiceSubscriptions.GetOrAdd(
        //    message.ServiceId,
        //    a => new ConcurrentDictionary<ServiceSubscriptionId, WssServiceSubscription>());
        //if (connections.TryAdd(subscription.Id, subscription) == false)
        //{
        //    Logger.LogError("Cannot add subscription");
        //    return;
        //}
        //}
        //finally
        //{
        //    //SubscribeTcss.TryRemove(message.ServiceSubscriptionId, out _);
        //}
    }
    private async Task Receive_Unsubscribe_FromClientAsync(UnsubscribeDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_Unsubscribe_FromClientAsync({serviceId}, {sessionId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.ServiceId, message.SessionId);

        //var completion = new TaskCompletionSource<UnsubscribeAckDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        //if (UnsubscribeTcss.TryAdd(message.ServiceSubscriptionId, completion) == false)
        //{
        //    Logger.LogError("Cannot add completion");
        //    return;
        //}

        //try
        //{
        if (ServiceSubscriptions.TryGetServiceSubscription(message.ServiceSubscriptionId, out var subscription) == false)
        {
            Logger.LogError("Cannot find subscription to remove");
            return;
        }

        //var connections = ConnectedServiceSubscriptions.GetOrAdd(
        //message.ServiceId,
        //a => new ConcurrentDictionary<ServiceSubscriptionId, WssServiceSubscription>());
        //if (connections.TryRemove(message.ServiceSubscriptionId, out var subscription) == false)
        //{
        //    Logger.LogError("Cannot remove subscription");
        //    return;
        //}
        await subscription.DisposeAsync(); // Dit stuurt de unregister

        //var ack = await completion.Task.WaitAsync(connectionLifecycleCt);
        //}
        //finally
        //{
        //    //UnsubscribeTcss.TryRemove(message.ServiceSubscriptionId, out _);
        //}
    }

    private ValueTask RecordMethodCallAsync(RoutingDto routing, CancellationToken ct, string? clientPath)
    {
        // Bound and encode untrusted protocol identifiers; do not record arguments or tokens.
        static string Segment(string value) => string.IsNullOrEmpty(value) || value.Length > 256 ? "unknown" : Uri.EscapeDataString(value);
        var method = routing.MethodId.Value;
        if (method.EndsWith("$binary-v1", StringComparison.Ordinal))
            method = method[..^"$binary-v1".Length];
        else if (method.EndsWith("$formfile-v1", StringComparison.Ordinal))
            method = method[..^"$formfile-v1".Length];
        var requestMethod = $"WSS {Segment(routing.ServiceId.Value)}/{Segment(method)}";
        FabricClient.ApiTraffic.RecordWssCall(AuthenticationService.UserId?.Value, ClientConnectionId.Value.ToString());
        return AuthenticationService.RecordRequestAsync(clientPath ?? "/", ct, requestMethod);
    }

    private async Task Receive_SendAndForgetRequest_FromClientAsync(SendRequestClientDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_SendRequest_FromClientAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

        using (message)
        {
            if (message.StateIsChanged)
                await AuthenticationService.UpdateStateDataAsync(message.StateData, connectionLifecycleCt);

            //try
            //{

            await RecordMethodCallAsync(message.Routing, connectionLifecycleCt, message.ClientPath);
            await Send_SendAndForgetRequest_ToServiceAsync(message, connectionLifecycleCt);
        }

        //    var stateIsChanged = AuthenticationService.IsStateDataChanged();
        //    var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
        //    await Sender.Send_SendRequestDone_ToClientAsync(
        //        new SendRequestDoneClientDto(
        //            message.Routing,
        //            false,
        //            null,
        //            null,
        //            stateIsChanged,
        //            stateData
        //        ), connectionLifecycleCt);
        //}
        //catch (TaskCanceledException ex)
        //{
        //    var stateIsChanged = AuthenticationService.IsStateDataChanged();
        //    var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
        //    await Sender.Send_SendRequestDone_ToClientAsync(
        //        new SendRequestDoneClientDto(
        //            message.Routing,
        //            true,
        //            ex.Message,
        //            ex.InnerException?.Message,
        //            stateIsChanged,
        //            stateData
        //        ), connectionLifecycleCt);
        //}
        //catch (Exception ex)
        //{
        //    var stateIsChanged = AuthenticationService.IsStateDataChanged();
        //    var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
        //    await Sender.Send_SendRequestDone_ToClientAsync(
        //        new SendRequestDoneClientDto(
        //            message.Routing,
        //            false,
        //            ex.Message,
        //            ex.InnerException?.Message,
        //            stateIsChanged,
        //            stateData
        //        ), connectionLifecycleCt);
        //}
    }

    private async Task Receive_SendRequest_FromClientAsync(SendRequestClientDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_SendRequest_FromClientAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

        using (message)
        {
            // Create cancellation token
            using var timeoutCts = new CancellationTokenSourceDispose(message.Routing.Timeout, connectionLifecycleCt);
            if (WssReceivedTimeouts.TryAdd(message.Routing.RequestId, timeoutCts) == false)
            {
                Logger.LogError("Cannot add timeout");
                return;
            }
            var ct = timeoutCts.Token;

            try
            {
                if (message.StateIsChanged)
                    await AuthenticationService.UpdateStateDataAsync(message.StateData, ct);

                await RecordMethodCallAsync(message.Routing, ct, message.ClientPath);
                await Send_SendRequest_ToServiceAsync(message, timeoutCts);

                var stateIsChanged = AuthenticationService.IsStateDataChanged();
                var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
                await Sender.Send_SendRequestDone_ToClientAsync(
                    new SendRequestDoneClientDto(
                        message.Routing,
                        false,
                        null,
                        stateIsChanged,
                        stateData
                    ), ct);
            }
            catch (TaskCanceledException ex)
            {
                Logger.LogError(ex, "Receive_SendRequest_FromClientAsync");

                var stateIsChanged = AuthenticationService.IsStateDataChanged();
                var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
                await Sender.Send_SendRequestDone_ToClientAsync(
                    new SendRequestDoneClientDto(
                        message.Routing,
                        true,
                        new ExceptionDto(ex),
                        stateIsChanged,
                        stateData
                    ), ct);

                timeoutCts.Dispose();
                WssReceivedTimeouts.TryRemove(message.Routing.RequestId, out _);
            }
            catch (Exception ex)
            {
                FabricClient.ApiTraffic.RecordWssFailure();
                Logger.LogError(ex, "Receive_SendRequest_FromClientAsync");

                var stateIsChanged = AuthenticationService.IsStateDataChanged();
                var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
                await Sender.Send_SendRequestDone_ToClientAsync(
                    new SendRequestDoneClientDto(
                        message.Routing,
                        false,
                        new ExceptionDto(ex),
                        stateIsChanged,
                        stateData
                    ), ct);

                timeoutCts.Dispose();
                WssReceivedTimeouts.TryRemove(message.Routing.RequestId, out _);
            }
        }
    }
    private async Task Receive_SendRequestCancelled_FromClientAsync(SendRequestCancelledClientDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_SendRequestCancelled_FromClientAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

        if (message.StateIsChanged)
            await AuthenticationService.UpdateStateDataAsync(message.StateData, connectionLifecycleCt);

        if (WssReceivedTimeouts.TryRemove(message.Routing.RequestId, out var cts))
        {
            cts.Cancel();
            cts.Dispose();
        }

        var stateIsChanged = AuthenticationService.IsStateDataChanged();
        var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
        await Sender.Send_SendRequestDone_ToClientAsync(
            new SendRequestDoneClientDto(
                message.Routing,
                true,
                null,
                stateIsChanged,
                stateData
            ), connectionLifecycleCt);
    }
    private async Task Receive_FabricSendRequestDone_FromClientAsync(SendRequestDoneClientDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_SendRequestDone_FromClientAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

        if (message.StateIsChanged)
            await AuthenticationService.UpdateStateDataAsync(message.StateData, connectionLifecycleCt);

        await FabricClient.Handle_FabricSendRequestDone_FromClientAsync(message, connectionLifecycleCt);

        //if (WssReceivedTimeouts.TryRemove(message.Routing.RequestId, out var timeOut))
        //{
        //    timeOut.Dispose();
        //}
    }

    private async Task Receive_InvokeRequest_FromClientAsync(InvokeRequestClientDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_InvokeRequest_FromClientAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

        // Create cancellation token
        var timeoutCts = new CancellationTokenSourceDispose(message.Routing.Timeout, connectionLifecycleCt);
        if (WssReceivedTimeouts.TryAdd(message.Routing.RequestId, timeoutCts) == false)
        {
            Logger.LogError("Cannot add timeout");
            message.Dispose();
            return;
        }
        var ct = timeoutCts.Token;

        try
        {
            if (message.StateIsChanged)
                await AuthenticationService.UpdateStateDataAsync(message.StateData, ct);

            // Get the enumerable
            await RecordMethodCallAsync(message.Routing, ct, message.ClientPath);
            var enumerable = Send_InvokeRequest_ToServiceAsync(message, timeoutCts, ct);

            // Register it for streaming
            RegisterAsyncEnumerableArgumentByte(
                routing: message.Routing,
                argumentIndex: -1, // -1 is de response stream, min omdat hij terug gaat :) best logisch
                source: enumerable,
                timeoutCts: timeoutCts,
                onDone: async () =>
                {
                    message.Dispose();
                    WssReceivedTimeouts.TryRemove(message.Routing.RequestId, out _);
                    await UnRegisterAsyncEnumerableArgument(message.Routing, -1);

                    var stateIsChanged = AuthenticationService.IsStateDataChanged();
                    var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
                    await Sender.Send_InvokeRequestDone_ToClientAsync(
                        new InvokeRequestDoneClientDto(
                            message.Routing,
                            false,
                            null,
                            stateIsChanged,
                            stateData
                        ), ct);
                });

            var stateIsChanged = AuthenticationService.IsStateDataChanged();
            var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
            await Sender.Send_InvokeRequestAck_ToClientAsync(
                new InvokeRequestAckClientDto(
                    message.Routing,
                    true,
                    false,
                    null,
                    stateIsChanged,
                    stateData
                ), ct);
        }
        catch (TaskCanceledException ex)
        {
            Logger.LogError(ex, "Receive_InvokeRequest_FromClientAsync");

            var stateIsChanged = AuthenticationService.IsStateDataChanged();
            var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
            await Sender.Send_InvokeRequestAck_ToClientAsync(
                new InvokeRequestAckClientDto(
                    message.Routing,
                    false,
                    true,
                    new ExceptionDto(ex),
                    stateIsChanged,
                    stateData
                ), ct);

            timeoutCts.Dispose();
            WssReceivedTimeouts.TryRemove(message.Routing.RequestId, out _);
            message.Dispose();
        }
        catch (Exception ex)
        {
            FabricClient.ApiTraffic.RecordWssFailure();
            Logger.LogError(ex, "Receive_InvokeRequest_FromClientAsync");

            var stateIsChanged = AuthenticationService.IsStateDataChanged();
            var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
            await Sender.Send_InvokeRequestAck_ToClientAsync(
                new InvokeRequestAckClientDto(
                    message.Routing,
                    false,
                    false,
                    new ExceptionDto(ex),
                    stateIsChanged,
                    stateData
                ), ct);

            timeoutCts.Dispose();
            WssReceivedTimeouts.TryRemove(message.Routing.RequestId, out _);
            message.Dispose();
        }
    }
    private async Task Receive_InvokeRequestCancelled_FromClientAsync(InvokeRequestCancelledClientDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_InvokeCancelled_FromClientAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

        if (message.StateIsChanged)
            await AuthenticationService.UpdateStateDataAsync(message.StateData, connectionLifecycleCt);

        if (WssReceivedTimeouts.TryRemove(message.Routing.RequestId, out var cts))
        {
            cts.Cancel();
            cts.Dispose();
        }
    }
    private async Task Receive_FabricInvokeRequestAck_FromClientAsync(InvokeRequestAckClientDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_InvokeRequestAck_FromClientAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

        if (message.StateIsChanged)
            await AuthenticationService.UpdateStateDataAsync(message.StateData, connectionLifecycleCt);

        await FabricClient.Handle_FabricInvokeRequestAck_FromClientAsync(message, connectionLifecycleCt);
    }
    private async Task Receive_FabricInvokeRequestDone_FromClientAsync(InvokeRequestDoneClientDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_InvokeRequestDone_FromClientAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

        if (message.StateIsChanged)
            await AuthenticationService.UpdateStateDataAsync(message.StateData, connectionLifecycleCt);

        await FabricClient.Handle_FabricInvokeRequestDone_FromClientAsync(message, connectionLifecycleCt);
    }

    private async Task Receive_StreamingRequest_FromClientAsync(StreamingRequestClientDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_StreamingRequest_FromClientAsync({RequestId}, {ServiceId}, {MethodId}, {index})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId, message.ArgumentIndex);

        if (message.StateIsChanged)
            await AuthenticationService.UpdateStateDataAsync(message.StateData, connectionLifecycleCt);

        if (WssReceivedTimeouts.TryGetValue(message.Routing.RequestId, out var timeout))
            timeout.CancelAfter(message.Routing.Timeout);
        var ct = timeout?.Token ?? connectionLifecycleCt;

        var response = await FabricClient.Handle_StreamingRequest_FromClientAsync(message, ct);
        if (response == null)
        {
            await Send_StreamingResponse_ToClientAsync(new StreamingResponseDto(
                message.Routing,
                message.ArgumentIndex,
                message.StreamId,
                true,
                false,
                new ExceptionDto("Could not get response, enumerator might be freed", null, Environment.StackTrace),
                PooledBuffer.Empty), ct);
            return;
        }

        try
        {
            await Send_StreamingResponse_ToClientAsync(response.Response, ct);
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
    private async Task Receive_StreamingResponse_FromClientAsync(StreamingResponseClientDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_StreamingResponse_FromClientAsync({RequestId}, {ServiceId}, {MethodId}, {index})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId, message.ArgumentIndex);

        if (message.StateIsChanged)
            await AuthenticationService.UpdateStateDataAsync(message.StateData, connectionLifecycleCt);

        if (WssReceivedTimeouts.TryGetValue(message.Routing.RequestId, out var timeout))
            timeout.CancelAfter(message.Routing.Timeout);
        var ct = timeout?.Token ?? connectionLifecycleCt;

        FabricClient.Handle_StreamingResponse_FromClientAsync(message, ct);
        UntrackCompletedStream(message);
    }

    private async Task Receive_FabricStreamingRequest_FromClientAsync(StreamingRequestClientDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_FabricStreamingRequest_FromClientAsync({RequestId}, {ServiceId}, {MethodId}, {index})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId, message.ArgumentIndex);

        if (message.StateIsChanged)
            await AuthenticationService.UpdateStateDataAsync(message.StateData, connectionLifecycleCt);

        if (WssReceivedTimeouts.TryGetValue(message.Routing.RequestId, out var timeout))
            timeout.CancelAfter(message.Routing.Timeout);
        var ct = timeout?.Token ?? connectionLifecycleCt;

        await FabricClient.Handle_FabricStreamingRequest_FromClientAsync(message, ct);
    }
    private async Task Receive_FabricStreamingResponse_FromClientAsync(StreamingResponseClientDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_FabricStreamingResponse_FromClientAsync({RequestId}, {ServiceId}, {MethodId}, {index})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId, message.ArgumentIndex);

        if (message.StateIsChanged)
            await AuthenticationService.UpdateStateDataAsync(message.StateData, connectionLifecycleCt);

        if (WssReceivedTimeouts.TryGetValue(message.Routing.RequestId, out var timeout))
            timeout.CancelAfter(message.Routing.Timeout);
        var ct = timeout?.Token ?? connectionLifecycleCt;

        await FabricClient.Handle_FabricStreamingResponse_FromClientAsync(message, ct);

        UntrackCompletedStream(message);
    }
    //private async Task Receive_Log_FromClientAsync(LogDto log, CancellationToken connectionLifecycleCt)
    //{
    //    try
    //    {
    //        if (log.Category == null)
    //            return;

    //        var logger = LoggerFactory.CreateLogger(log.Category);

    //        var originalFormat = $"{(log.Source ?? "").ToUpper()}{(log.Source == null ? "" : " ")}{(log.MessageTemplate ?? log.Message)}";
    //        // Reconstruct structured logging state
    //        var state = new List<KeyValuePair<string, object?>>
    //        {
    //            new("{OriginalFormat}", originalFormat)
    //        };

    //        foreach (var property in log.Properties)
    //            state.Add(new(property.Key, property.Value));

    //        // Reconstruct exception (if available)
    //        Exception? exception = log.ExceptionDetails != null
    //            ? new RemoteException(
    //                log.ExceptionDetails,
    //                null, // inner exception?
    //                null) // stacktrace?
    //            : null;

    //        // Log locally on the server
    //        logger.Log(
    //            log.Level,
    //            new EventId(log.EventId, log.EventName),
    //            state,
    //            exception,
    //            (_, _) => log.Message);

    //        // Forward original DTO to Fabric
    //        await FabricClient.Handle_Log(log, connectionLifecycleCt);
    //    }
    //    catch (OperationCanceledException) when (connectionLifecycleCt.IsCancellationRequested)
    //    {
    //        throw;
    //    }
    //    catch (Exception ex)
    //    {
    //        Logger.LogError(ex, "Receive_Log_FromClientAsync failed");
    //    }
    //}

    #endregion

    #region Sender

    // Directe calls
    public Task Send_FabricSendAndForgetRequest_ToClientAsync(SendRequestDto sendRequest, CancellationToken ct)
    {
        var stateIsChanged = AuthenticationService.IsStateDataChanged();
        var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
        var sendRequestClient = new SendRequestClientDto(sendRequest.Routing, sendRequest.BinaryData, stateIsChanged, stateData);
        return Sender.Send_FabricSendAndForgetRequest_ToClientAsync(sendRequestClient, ct);
    }

    public Task Send_FabricSendRequest_ToClientAsync(SendRequestDto sendRequest, CancellationToken ct)
    {
        var stateIsChanged = AuthenticationService.IsStateDataChanged();
        var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
        var sendRequestClient = new SendRequestClientDto(sendRequest.Routing, sendRequest.BinaryData, stateIsChanged, stateData);
        return Sender.Send_FabricSendRequest_ToClientAsync(sendRequestClient, ct);
    }
    public Task Send_FabricSendRequestCancelled_ToClientAsync(SendRequestCancelledDto cancel, CancellationToken ct)
    {
        var stateIsChanged = AuthenticationService.IsStateDataChanged();
        var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
        var invokeRequestCancelledClient = new SendRequestCancelledClientDto(cancel.Routing, cancel.Reason, stateIsChanged, stateData);
        return Sender.Send_FabricSendRequestCancelled_ToClientAsync(invokeRequestCancelledClient, ct);
    }

    public Task Send_FabricInvokeRequest_ToClientAsync(InvokeRequestDto invokeRequest, CancellationToken ct)
    {
        var stateIsChanged = AuthenticationService.IsStateDataChanged();
        var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
        var invokeRequestClient = new InvokeRequestClientDto(invokeRequest.Routing, invokeRequest.BinaryData, stateIsChanged, stateData);
        return Sender.Send_FabricInvokeRequest_ToClientAsync(invokeRequestClient, ct);
    }
    public Task Send_FabricInvokeRequestCancelled_ToClientAsync(InvokeRequestCancelledDto cancel, CancellationToken ct)
    {
        var stateIsChanged = AuthenticationService.IsStateDataChanged();
        var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
        var invokeRequestCancelledClient = new InvokeRequestCancelledClientDto(cancel.Routing, cancel.Reason, stateIsChanged, stateData);
        return Sender.Send_FabricInvokeRequestCancelled_ToClientAsync(invokeRequestCancelledClient, ct);
    }

    public async Task Send_StreamingRequest_ToClientAsync(StreamingRequestDto request, CancellationToken ct)
    {
        TrackClientStream(request, viaFabric: false);
        var stateIsChanged = AuthenticationService.IsStateDataChanged();
        var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
        var streamingRequestClient = new StreamingRequestClientDto(
            request.Routing,
            request.ArgumentIndex,
            request.StreamId,
            request.Cancelled,
            stateIsChanged,
            stateData);
        await Sender.Send_StreamingRequest_ToClientAsync(streamingRequestClient, ct);
    }
    public async Task Send_StreamingResponse_ToClientAsync(StreamingResponseDto response, CancellationToken ct)
    {
        var stateIsChanged = AuthenticationService.IsStateDataChanged();
        var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
        var streamingResponseClient = new StreamingResponseClientDto(
            response.Routing,
            response.ArgumentIndex,
            response.StreamId,
            response.IsCompleted,
            response.IsCancelled,
            response.Exception,
            response.BinaryData,
            stateIsChanged,
            stateData);
        await Sender.Send_StreamingResponse_ToClientAsync(streamingResponseClient, ct);
    }
    public async Task Send_FabricStreamingRequest_ToClientAsync(StreamingRequestDto request, CancellationToken ct)
    {
        TrackClientStream(request, viaFabric: true);

        var stateIsChanged = AuthenticationService.IsStateDataChanged();
        var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
        var streamingRequestClient = new StreamingRequestClientDto(
            request.Routing,
            request.ArgumentIndex,
            request.StreamId,
            request.Cancelled,
            stateIsChanged,
            stateData);

        await Sender.Send_FabricStreamingRequest_ToClientAsync(streamingRequestClient, ct);
    }
    public async Task Send_FabricStreamingResponse_ToClientAsync(StreamingResponseDto streamingResponse, CancellationToken ct)
    {
        var stateIsChanged = AuthenticationService.IsStateDataChanged();
        var stateData = stateIsChanged ? AuthenticationService.GetStateData() : null;
        var streamingResponseClient = new StreamingResponseClientDto(
            streamingResponse.Routing,
            streamingResponse.ArgumentIndex,
            streamingResponse.StreamId,
            streamingResponse.IsCompleted,
            streamingResponse.IsCancelled,
            streamingResponse.Exception,
            streamingResponse.BinaryData,
            stateIsChanged,
            stateData);
        await Sender.Send_FabricStreamingResponse_ToClientAsync(streamingResponseClient, ct);
    }

    public async Task Send_OnDisconnected_ToClientAsync(CancellationToken ct)
    {
        await Sender.Send_FabricDisconnected_ToClientAsync(new FabricDisconnectedDto(false), ct);

        await ResetActivity(ct);
    }

    private async Task ResetActivity(CancellationToken ct)
    {
        foreach (var key in WssReceivedTimeouts.Keys)
        {
            ct.ThrowIfCancellationRequested();
            if (WssReceivedTimeouts.TryRemove(key, out var timeout))
            {
                timeout.Cancel();
                timeout.Dispose();
            }
        }
    }

    public async Task Send_OnRestoreSubscriptions_ToClientAsync(CancellationToken ct)
    {
        await Sender.Send_FabricRestoreSubscriptions_ToClientAsync(new FabricRestoreSubscriptionsDto(false), ct);
    }

    public async Task Send_SubscribeAck_ToClientAsync(SubscribeAckDto message, CancellationToken ct)
    {
        //if (SubscribeTcss.TryRemove(message.SubscribeDto.ServiceSubscriptionId, out var completion))
        //{
        //    if (message.Cancelled)
        //        completion.SetCanceled(ct);
        //    else if (message.Exception != null)
        //        completion.SetException(new RemoteException(message.Exception));
        //    else
        //        completion.SetResult(message);
        //}

        await Sender.Send_SubscribeAck_ToClientAsync(message, ct);
    }
    public async Task Send_UnsubscribeAck_ToClientAsync(UnsubscribeAckDto message, CancellationToken ct)
    {
        //if (UnsubscribeTcss.TryRemove(message.UnsubscribeDto.ServiceSubscriptionId, out var completion))
        //{
        //    if (message.Cancelled)
        //        completion.SetCanceled(ct);
        //    else if (message.Exception != null)
        //        completion.SetException(new RemoteException(message.Exception));
        //    else
        //        completion.SetResult(message);
        //}

        await Sender.Send_UnsubscribeAck_ToClientAsync(message, ct);
    }

    #endregion

    #region Calls naar de service 

    protected abstract Task Send_SendAndForgetRequest_ToServiceAsync(SendRequestDto sendRequest, CancellationToken ct);
    protected abstract Task Send_SendRequest_ToServiceAsync(SendRequestDto sendRequest, CancellationTokenSourceDispose timeoutCts);
    protected abstract IAsyncEnumerable<PooledBuffer> Send_InvokeRequest_ToServiceAsync(InvokeRequestDto invokeRequest, CancellationTokenSourceDispose timeoutCts, CancellationToken ct);

    #endregion

    #region Calls vanuit gegenereerde code

    public void RegisterAsyncEnumerableArgumentByte(RoutingDto routing, int argumentIndex, IAsyncEnumerable<PooledBuffer> source, CancellationTokenSourceDispose timeoutCts, Func<Task> onDone)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} RegisterAsyncEnumerableArgumentByte({serviceId}, {methodId}, {requestId}, {argumentIndex})", DateTime.Now.ToString("HH:mm:ss.fff"), routing.ServiceId, routing.MethodId, routing.RequestId, argumentIndex);

        if (StreamingCache.StreamingRequestHandlers.TryAdd(
            new(routing.RequestId, argumentIndex),
            new AsyncEnumerableRegistration<PooledBuffer>(
                async (activeStreams, streamId, cancelled, ct) =>
                {
                    var stream = activeStreams.GetOrAdd(
                        streamId,
                        _ =>
                        {
                            var cts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token);
                            return new AsyncEnumerableRegistrationInstance<PooledBuffer>(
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
                            hasNext ? stream.enumerator.Current : PooledBuffer.Empty);

                        if (!hasNext)
                            await Cleanup();

                        return new AsyncEnumerableRegistrationResponse(response, hasNext ? null : onDone);
                    }
                    catch (OperationCanceledException ex) when (
                        ct.IsCancellationRequested ||
                        timeoutCts.IsCancellationRequested)
                    {
                        Logger.LogError(ex, "Cancelled");

                        await Cleanup();

                        return new AsyncEnumerableRegistrationResponse(
                            new StreamingResponseDto(
                            routing,
                            argumentIndex,
                            streamId,
                            true,
                            true,
                            new ExceptionDto(ex),
                            PooledBuffer.Empty), onDone);
                    }
                    catch (Exception ex)
                    {
                        if (argumentIndex == -1) FabricClient.ApiTraffic.RecordWssFailure();
                        Logger.LogError(ex, "RegisterAsyncEnumerableArgumentByte");

                        await Cleanup();

                        return new AsyncEnumerableRegistrationResponse(
                            new StreamingResponseDto(
                            routing,
                            argumentIndex,
                            streamId,
                            true,
                            false,
                            new ExceptionDto(ex),
                            PooledBuffer.Empty), onDone);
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
        {
            await registration.DisposeAsync();
        }
    }

    protected IAsyncEnumerable<T> RegisterRemoteAsyncEnumerableArgument<T>(RoutingDto routing, int argumentIndex, Func<PooledBuffer, T> deserializer, CancellationTokenSourceDispose timeoutCts)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace(
                "{now} RegisterRemoteAsyncEnumerableArgument({routing}, {argumentIndex})",
                DateTime.Now.ToString("HH:mm:ss.fff"),
                routing,
                argumentIndex);

        return new RemoteAsyncEnumerable<T>(
            timeoutCts: timeoutCts,
            construct: (StreamId streamId, IRemoteAsyncEnumerator<T> enumerator, CancellationToken ct) =>
            {
                var key = new RequestArgumentIndexStreamDto(routing.RequestId, argumentIndex, streamId);
                if (StreamingCache.StreamingResponseHandlers.TryAdd(key, response =>
                {
                    using (response)
                    {
                        if (response.IsCancelled)
                        {
                            enumerator.Complete(new TaskCanceledException(response.Exception?.Message));
                            return;
                        }

                        if (response.Exception != null)
                        {
                            enumerator.Complete(new RemoteException(response.Exception));
                            return;
                        }

                        if (response.IsCompleted)
                        {
                            enumerator.Complete();
                            return;
                        }

                        try
                        {
                            enumerator.Push(deserializer.Invoke(response.BinaryData));
                        }
                        catch (Exception ex)
                        {
                            Logger.LogError(ex, "RegisterRemoteAsyncEnumerableArgument push");

                            enumerator.Complete(ex);
                        }
                    }
                }) == false)
                {
                    Logger.LogError("Cannot add remote");
                    return;
                }
            },

            requestNext: (StreamId streamId, IRemoteAsyncEnumerator<T> enumerator, CancellationToken ct) =>
            {
                return Send_StreamingRequest_ToClientAsync(
                    new StreamingRequestDto(
                        routing,
                        argumentIndex,
                        streamId,
                        false),
                    ct);
            },

            cancelled: (StreamId streamId, IRemoteAsyncEnumerator<T> enumerator) =>
            {
                return Send_StreamingRequest_ToClientAsync(
                    new StreamingRequestDto(
                        routing,
                        argumentIndex,
                        streamId,
                        true),
                    default);
            },

            dispose: (StreamId streamId) =>
            {
                var key = new RequestArgumentIndexStreamDto(routing.RequestId, argumentIndex, streamId);
                StreamingCache.StreamingResponseHandlers.TryRemove(key, out _);
            });
    }

    #endregion

    #region Dashboard

    private readonly ConcurrentQueue<(double time, long bytes)> SendBytesLogger = new();
    private readonly ConcurrentQueue<(double time, long bytes)> ReceivedBytesLogger = new();
    public void EnqueueSend(long size)
    {
        SendBytesLogger.Enqueue((Stopwatch.Elapsed.TotalSeconds, size));
        FabricClient.ApiTraffic.RecordWssSent(size);
    }
    public void EnqueueReceive(long size)
    {
        ReceivedBytesLogger.Enqueue((Stopwatch.Elapsed.TotalSeconds, size));
        FabricClient.ApiTraffic.RecordWssReceived(size);
    }

    public (int count, long bytes) GetSendBytesPerSecond() => GetSpeed(SendBytesLogger);
    public (int count, long bytes) GetReceiveBytesPerSecond() => GetSpeed(ReceivedBytesLogger);
    private (int count, long bytes) GetSpeed(ConcurrentQueue<(double time, long bytes)> queue)
    {
        var interval = 1.0;
        var now = Stopwatch.Elapsed.TotalSeconds;

        // Verwijder oude entries
        while (queue.TryPeek(out var entry) && entry.time < now - interval)
            queue.TryDequeue(out _);

        var bytes = 0L;
        var count = 0;
        foreach (var item in queue)
        {
            bytes += item.bytes;
            count++;
        }
        return new((int)(count / interval), (int)(bytes / interval));
    }

    #endregion

    private void TrackClientStream(StreamingRequestDto request, bool viaFabric)
    {
        var key = new RequestArgumentIndexStreamDto(request.Routing.RequestId, request.ArgumentIndex, request.StreamId);
        if (request.Cancelled)
        {
            PendingClientStreams.TryRemove(key, out _);
            return;
        }

        if (Volatile.Read(ref disconnecting) != 0)
            throw new OperationCanceledException("The WSS client disconnected.");
        PendingClientStreams[key] = (request.Routing, viaFabric);
        if (Volatile.Read(ref disconnecting) != 0)
        {
            PendingClientStreams.TryRemove(key, out _);
            throw new OperationCanceledException("The WSS client disconnected.");
        }
    }

    private void UntrackCompletedStream(StreamingResponseDto message)
    {
        if (message.IsCompleted || message.IsCancelled)
            PendingClientStreams.TryRemove(new(message.Routing.RequestId, message.ArgumentIndex, message.StreamId), out _);
    }

    private async Task CancelClientStreamsAsync()
    {
        if (Interlocked.Exchange(ref disconnecting, 1) != 0)
            return;

        foreach (var (streamKey, _) in PendingClientStreams.ToArray())
        {
            if (!PendingClientStreams.TryRemove(streamKey, out var stream))
                continue;

            var cancellation = new StreamingResponseClientDto(
                stream.Routing,
                streamKey.ArgumentIndex,
                streamKey.StreamId,
                true,
                true,
                new ExceptionDto("The WSS client disconnected while a stream response was pending.", null, null),
                PooledBuffer.Empty, false, null);

            try
            {
                if (stream.ViaFabric)
                    await FabricClient.Handle_FabricStreamingResponse_FromClientAsync(cancellation, CancellationToken.None);
                else
                    FabricClient.Handle_StreamingResponse_FromClientAsync(cancellation, CancellationToken.None);
            }
            catch (Exception ex)
            {
                Logger.LogError(
                    ex,
                    "Failed to cancel pending Fabric stream {RequestId}/{StreamId} after WSS client disconnect.",
                    streamKey.RequestId,
                    streamKey.StreamId);
            }
        }

    }

    public async ValueTask DisposeAsync()
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("DisposeAsync()");

        await CancelClientStreamsAsync();
        Connections.RemoveConnection(ClientConnectionId);

        foreach (var serviceSubscription in ServiceSubscriptions.All
            .Where(subscription => subscription.ClientConnectionId == ClientConnectionId)
            .ToArray())
        {
            try
            {
                ServiceSubscriptions.Remove(serviceSubscription);
                await serviceSubscription.DisposeAsync();
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Error while disposing service subscription {serviceSubscription.Id}", serviceSubscription.Id);
            }
        }

        foreach (var timeout in WssReceivedTimeouts.Values)
        {
            timeout.Cancel();
            timeout.Dispose();
        }



        //// Shared streaming handler
        //foreach (var key in StreamingCache.StreamingRequestHandlers.Keys)
        //{
        //    if (StreamingCache.StreamingRequestHandlers.TryRemove(key, out var handler))
        //    {
        //        await handler.DisposeAsync();
        //    }
        //}
        //foreach (var key in StreamingCache.StreamingResponseHandlers.Keys)
        //{
        //    if (StreamingCache.StreamingResponseHandlers.TryRemove(key, out var handler))
        //    {
        //        handler.Invoke(new StreamingHandler(true, true, new ExceptionDto("Connection failed"), []));
        //    }
        //}

        GC.SuppressFinalize(this);
    }

}
