using gAPI.Core.Dtos;
using gAPI.Core.Helpers;
using gAPI.Core.Ids;
using gAPI.Core.Interfaces;
using gAPI.Core.Server.Collections;
using gAPI.Core.Server.Config;
using gAPI.Core.Server.Dtos;
using gAPI.Core.Server.Enums;
using gAPI.Core.Server.Helpers;
using gAPI.Core.Server.Interfaces;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace gAPI.Core.Server.Fabric;

public sealed partial class BusFabricClient
{
    public BusFabricClient(
        SessionCache sessionCache,
        StreamingCache streamingCache,
        ILoggerFactory loggerFactory,
        ServiceBusConfig ServiceBusConfig)
    {
        StreamingCache = streamingCache;
        Logger = loggerFactory.CreateLogger<BusFabricClient>();
        Config = ServiceBusConfig;

        if (!string.IsNullOrEmpty(ServiceBusConfig.ConnectionString))
        {
            if (ServiceBusConfig.ConnectionString.Contains('='))
            {
                var parts = ServiceBusConfig.ConnectionString!.Split(';')
                    .Where(x => x.Contains('='))
                    .Select(x => x.Split(['='], 2))
                    .ToDictionary(x => x[0].Trim(), x => x[1].Trim(), StringComparer.OrdinalIgnoreCase);

                var name = string.Empty;
                if (!parts.TryGetValue("Server", out var host))
                    throw new Exception("Fabric ConnectionString must contain 'Server' parameter");
                if (!parts.TryGetValue("Port", out var portString))
                    throw new Exception("Fabric ConnectionString must contain 'Port' parameter");
                if (!int.TryParse(portString, out var port))
                    throw new Exception("Fabric ConnectionString 'Port' parameter must be an int");
                parts.TryGetValue("Name", out name);

                Host = host;
                Port = port;
                Name = name ?? string.Empty;
            }
            else if (Uri.TryCreate(ServiceBusConfig.ConnectionString, UriKind.Absolute, out var uri))
            {
                Host = uri.Host;
                Port = uri.Port > 0 ? uri.Port : 9000;
            }
            else if (ServiceBusConfig.ConnectionString.Contains(':'))
            {
                var split = ServiceBusConfig.ConnectionString.Split(':');
                Host = split[0].Trim();
                Port = int.TryParse(split[1].Trim(), out var p) ? p : 9000;
            }
            else
            {
                Host = ServiceBusConfig.ConnectionString.Trim();
                Port = 9000;
            }
        }
        else
        {
            throw new Exception("Bus fabric config not set");
        }

        Sender = new BusFabricClientSender(this, loggerFactory);
    }

    readonly ILogger Logger;

    public ServiceBusConfig Config { get; }

    readonly string Host;
    readonly int Port;
    readonly string Name = string.Empty;

    readonly BusFabricClientSender Sender;
    readonly StreamingCache StreamingCache;

    public readonly ConcurrentDictionary<RequestId, CancellationTokenSourceDispose> BusReceivedTimeouts = [];
    public readonly ConcurrentDictionary<RequestId, CancellationTokenSourceDispose> BusSenderTimeouts = [];

    public readonly ConcurrentDictionary<ServiceSubscriptionId, TaskCompletionSource<BusSubscribeAckDto>> BusSubscribeTcss = [];
    public readonly ConcurrentDictionary<ServiceSubscriptionId, TaskCompletionSource<BusUnsubscribeAckDto>> BusUnsubscribeTcss = [];

    public readonly ConcurrentDictionary<BusRoutingDto, TaskCompletionSource<BusSendRequestDoneDto>> PendingBusSendRequestDones = [];
    public readonly ConcurrentDictionary<BusRoutingDto, TaskCompletionSource<BusInvokeRequestAckDto>> PendingBusInvokeRequestAcks = [];
    public readonly ConcurrentDictionary<BusRoutingDto, TaskCompletionSource<BusInvokeRequestDoneDto>> PendingBusInvokeRequestDones = [];

    public readonly ConcurrentDictionary<RequestArgumentIndexDto, IBusAsyncEnumerableRegistration> BusStreamingRequestHandlers = [];
    public readonly ConcurrentDictionary<RequestArgumentIndexStreamDto, Action<StreamingHandler>> BusStreamingResponseHandlers = [];


    private async Task ResetActivityAsync()
    {
        // Eerst de timeouts laten throwen
        foreach (var key in BusReceivedTimeouts.Keys)
        {
            if (BusReceivedTimeouts.TryRemove(key, out var timeout))
            {
                timeout.Cancel();
                timeout.Dispose();
            }
        }
        foreach (var key in BusSenderTimeouts.Keys)
        {
            if (BusSenderTimeouts.TryRemove(key, out var timeout))
            {
                timeout.Cancel();
                timeout.Dispose();
            }
        }

        // Dan de activiteiten alsnog stoppen.
        foreach (var key in BusSubscribeTcss.Keys)
        {
            if (BusSubscribeTcss.TryRemove(key, out var handler))
            {
                handler.TrySetCanceled();
            }
        }
        foreach (var key in BusUnsubscribeTcss.Keys)
        {
            if (BusUnsubscribeTcss.TryRemove(key, out var handler))
            {
                handler.TrySetCanceled();
            }
        }

        foreach (var key in PendingBusSendRequestDones.Keys)
        {
            if (PendingBusSendRequestDones.TryRemove(key, out var handler))
            {
                handler.TrySetCanceled();
            }
        }
        foreach (var key in PendingBusInvokeRequestAcks.Keys)
        {
            if (PendingBusInvokeRequestAcks.TryRemove(key, out var handler))
            {
                handler.TrySetCanceled();
            }
        }
        foreach (var key in PendingBusInvokeRequestDones.Keys)
        {
            if (PendingBusInvokeRequestDones.TryRemove(key, out var handler))
            {
                handler.TrySetCanceled();
            }
        }

        foreach (var key in BusStreamingRequestHandlers.Keys)
        {
            if (BusStreamingRequestHandlers.TryRemove(key, out var handler))
            {
                await handler.DisposeAsync();
            }
        }
        foreach (var key in BusStreamingResponseHandlers.Keys)
        {
            if (BusStreamingResponseHandlers.TryRemove(key, out var handler))
            {
                handler.Invoke(new StreamingHandler(true, true, new ExceptionDto("Connection failed"), PooledBuffer.Empty));
            }
        }
    }

    #region Receiver

    private async Task ReceiveKernel(BinaryReader binaryReader, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var messageType = BusFabricConverter.ReadHostToClientMessageType(binaryReader);

                if (Logger.IsEnabled(LogLevel.Trace))
                    Logger.LogTrace("{now} ReceiveKernel(messageType = {messageType})", DateTime.Now.ToString("HH:mm:ss.fff"), messageType);

                switch (messageType)
                {
                    case BusFabricHostToClientMessageEnum.RequestConnectionDisplayName:
                        await Sender.SendConnectionDisplayNameAsync(ct);
                        break;

                    case BusFabricHostToClientMessageEnum.SynchronizeFabricIds:
                        var synchronizeFabricIds = binaryReader.ReadSynchronizeBusFabricIdsDto(Config.MaxPackageSize ?? 512 * 1024);
                        Receive_SynchronizeFabricIds_FromFabricAsync(synchronizeFabricIds, ct);
                        break;

                    case BusFabricHostToClientMessageEnum.SubscribeAck:
                        var subscribeAck = binaryReader.ReadBusSubscribeAckDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                Received_SubscribeAck_FromFabric(subscribeAck, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Received_SubscribeAck_FromFabric({message})", subscribeAck);
                            }
                        }, ct);
                        break;
                    case BusFabricHostToClientMessageEnum.UnsubscribeAck:
                        var unsubscribeAck = binaryReader.ReadBusUnsubscribeAckDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                Received_UnsubscribeAck_FromFabric(unsubscribeAck, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Received_UnsubscribeAck_FromFabric({message})", unsubscribeAck);
                            }
                        }, ct);
                        break;

                    case BusFabricHostToClientMessageEnum.BusFireAndForget:
                        var busFireAndForget = binaryReader.ReadBusSendRequestDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Receive_BusFireAndForget_FromFabricAsync(busFireAndForget, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_BusFireAndForget_FromFabricAsync({message})", busFireAndForget);
                            }
                        }, ct);
                        break;
                    case BusFabricHostToClientMessageEnum.BusSendRequest:
                        var busSendRequest = binaryReader.ReadBusSendRequestDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Receive_BusSendRequest_FromFabricAsync(busSendRequest, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_BusSendRequest_FromFabricAsync({message})", busSendRequest);
                            }
                        }, ct);
                        break;
                    case BusFabricHostToClientMessageEnum.BusSendRequestCancelled:
                        var busSendRequestCancelled = binaryReader.ReadBusSendRequestCancelledDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                Receive_BusSendRequestCancelled_FromFabricAsync(busSendRequestCancelled, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_BusSendRequestCancelled_FromFabricAsync({message})", busSendRequestCancelled);
                            }
                        }, ct);
                        break;
                    case BusFabricHostToClientMessageEnum.BusSendRequestDone:
                        var busSendRequestAck = binaryReader.ReadBusSendRequestDoneDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                Receive_BusSendRequestAck_FromFabricAsync(busSendRequestAck, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_BusSendRequestAck_FromFabricAsync({message})", busSendRequestAck);
                            }
                        }, ct);
                        break;

                    case BusFabricHostToClientMessageEnum.BusInvokeRequest:
                        var busInvokeRequest = binaryReader.ReadBusInvokeRequestDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Receive_BusInvokeRequest_FromFabricAsync(busInvokeRequest, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_BusInvokeRequest_FromFabricAsync({message})", busInvokeRequest);
                            }
                        }, ct);
                        break;
                    case BusFabricHostToClientMessageEnum.BusInvokeRequestCancelled:
                        var busInvokeRequestCancelled = binaryReader.ReadBusInvokeRequestCancelledDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                Receive_BusInvokeRequestCancelled_FromFabricAsync(busInvokeRequestCancelled, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_BusInvokeRequestCancelled_FromFabricAsync({message})", busInvokeRequestCancelled);
                            }
                        }, ct);
                        break;
                    case BusFabricHostToClientMessageEnum.BusInvokeRequestAck:
                        var busInvokeResponseAck = binaryReader.ReadBusInvokeRequestAckDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                Receive_BusInvokeRequestAck_FromFabricAsync(busInvokeResponseAck, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_BusInvokeRequestAck_FromFabricAsync({message})", busInvokeResponseAck);
                            }
                        }, ct);
                        break;
                    case BusFabricHostToClientMessageEnum.BusInvokeRequestDone:
                        var busInvokeResponseDone = binaryReader.ReadBusInvokeRequestDoneDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Receive_BusInvokeRequestDone_FromFabricAsync(busInvokeResponseDone, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_BusInvokeRequestDone_FromFabricAsync({message})", busInvokeResponseDone);
                            }
                        }, ct);
                        break;

                    case BusFabricHostToClientMessageEnum.BusStreamingRequest:
                        var busStreamingRequest_ResponseEnumerable = binaryReader.ReadBusStreamingRequestDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Receive_BusStreamingRequest_FromFabricAsync(busStreamingRequest_ResponseEnumerable, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_BusStreamingRequest_FromFabricAsync({message})", busStreamingRequest_ResponseEnumerable);
                            }
                        }, ct);
                        break;
                    case BusFabricHostToClientMessageEnum.BusStreamingResponse:
                        var busStreamingResponse_ResponseEnumerable = binaryReader.ReadBusStreamingResponseDto(Config.MaxPackageSize ?? 512 * 1024);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                Receive_BusStreamingResponse_FromFabricAsync(busStreamingResponse_ResponseEnumerable, ct);
                            }
                            catch (Exception ex)
                            {
                                Logger.LogError(ex, "Receive_BusStreamingResponse_FromFabricAsync({message})", busStreamingResponse_ResponseEnumerable);
                            }
                        }, ct);
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(
                "FabricClient #{Id.Value}: Exception occured, probably disconnect, restarting fabric client\r\n{ex}",
                FabricConnectionId?.Value,
                ex);
        }
    }

    private void Receive_SynchronizeFabricIds_FromFabricAsync(SynchronizeBusFabricIdsDto synchronizeFabricIds, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_SynchronizeFabricIds_FromFabricAsync({synchronizeFabricIds})", DateTime.Now.ToString("HH:mm:ss.fff"), synchronizeFabricIds);

        FabricConnectionId = synchronizeFabricIds.FabricConnectionId;
        FabricManagerId = synchronizeFabricIds.FabricManagerId;

        Volatile.Write(ref fabricConfirmed, true);
        if (AnnounceConnectionOnConsole)
            Console.WriteLine($"{DateTime.Now.ToString("HH:mm:ss.fff")} BusFabricClient {FabricConnectionId.Value} started");
    }

    private void Received_SubscribeAck_FromFabric(BusSubscribeAckDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now}: Received_SubscribeAck_FromFabric({ack})", DateTime.Now.ToString("HH:mm:ss.fff"), message);

        if (BusSubscribeTcss.TryRemove(message.SubscribeDto.ServiceSubscriptionId, out var completion))
        {
            if (message.Cancelled)
                completion.SetCanceled(connectionLifecycleCt);
            else if (message.Exception != null)
                completion.SetException(new RemoteException(message.Exception));
            else
                completion.SetResult(message);
        }
    }
    private void Received_UnsubscribeAck_FromFabric(BusUnsubscribeAckDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now}: Received_UnsubscribeAck_FromFabric({ack})", DateTime.Now.ToString("HH:mm:ss.fff"), message);

        if (BusUnsubscribeTcss.TryRemove(message.UnsubscribeDto.ServiceSubscriptionId, out var completion))
        {
            if (message.Cancelled)
                completion.SetCanceled(connectionLifecycleCt);
            else if (message.Exception != null)
                completion.SetException(new RemoteException(message.Exception));
            else
                completion.SetResult(message);
        }
    }

    private async Task Receive_BusFireAndForget_FromFabricAsync(BusSendRequestDto message, CancellationToken connectionLifecycleCt)
    {
        using (message)
        {
            if (Logger.IsEnabled(LogLevel.Trace))
                Logger.LogTrace("{now} Receive_BusFireAndForgetAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

            if (BusConnection == null)
                throw new Exception("Not started");

            await BusConnection.Send_FireAndForgetRequest_ToServiceAsync(message, connectionLifecycleCt);
        }
    }

    private async Task Receive_BusSendRequest_FromFabricAsync(BusSendRequestDto message, CancellationToken connectionLifecycleCt)
    {
        using (message)
        {
            if (Logger.IsEnabled(LogLevel.Trace))
                Logger.LogTrace("{now} Receive_BusSendRequest_FromFabricAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

            if (BusConnection == null)
                throw new Exception("Not started");

            using var timeoutCts = new CancellationTokenSourceDispose(message.Routing.Timeout, connectionLifecycleCt);
            if (BusReceivedTimeouts.TryAdd(message.Routing.RequestId, timeoutCts) == false)
            {
                Logger.LogError("Cannot add key");
                throw new Exception("Cannot add to cache");
            }
            var ct = timeoutCts.Token;

            try
            {
                await BusConnection.Send_SendRequest_ToServiceAsync(message, timeoutCts);
                await Sender.Send_BusSendRequestDone_ToFabricAsync(
                    new BusSendRequestDoneDto(
                        message.Routing,
                        false,
                        null),
                    ct);
            }
            catch (TaskCanceledException ex)
            {
                Logger.LogError(ex, "Task is cancelled");
                await Sender.Send_BusSendRequestDone_ToFabricAsync(
                    new BusSendRequestDoneDto(
                        message.Routing,
                        true,
                        new ExceptionDto(ex)),
                    ct);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Could not send data to fabric");
                await Sender.Send_BusSendRequestDone_ToFabricAsync(
                    new BusSendRequestDoneDto(
                        message.Routing,
                        false,
                        new ExceptionDto(ex)),
                    ct);
            }
            finally
            {
                BusReceivedTimeouts.TryRemove(message.Routing.RequestId, out _);
            }
        }
    }
    private void Receive_BusSendRequestCancelled_FromFabricAsync(BusSendRequestCancelledDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_BusSendRequestCancelled_FromFabricAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

        if (BusSenderTimeouts.TryRemove(message.Routing.RequestId, out var cts))
            cts.Cancel();
    }
    private void Receive_BusSendRequestAck_FromFabricAsync(BusSendRequestDoneDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_BusSendRequestAck_FromFabricAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

        if (PendingBusSendRequestDones.TryRemove(message.Routing, out var completion))
        {
            if (message.Cancelled)
                completion.SetCanceled(connectionLifecycleCt);
            else if (message.Exception != null)
                completion.SetException(new RemoteException(message.Exception));
            else
                completion.SetResult(message);
        }
    }

    private async Task Receive_BusInvokeRequest_FromFabricAsync(BusInvokeRequestDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_BusInvokeRequest_FromFabricAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

        if (BusConnection == null)
            throw new Exception("Not started");

        var timeoutCts = new CancellationTokenSourceDispose(message.Routing.Timeout, connectionLifecycleCt);
        BusReceivedTimeouts[message.Routing.RequestId] = timeoutCts;
        var ct = timeoutCts.Token;

        try
        {
            var enumerable = BusConnection.Send_InvokeRequest_ToServiceAsync(message, timeoutCts, timeoutCts.Token);
            RegisterBusAsyncEnumerableArgumentByte(
                message.Routing,
                -1,
                enumerable,
                timeoutCts,
                onDone: async () =>
                {
                    message.Dispose();
                    BusReceivedTimeouts.TryRemove(message.Routing.RequestId, out _);
                    await UnRegisterBusAsyncEnumerableArgument(message.Routing, -1);

                    await Sender.Send_BusInvokeRequestDone_ToFabricAsync(
                        new BusInvokeRequestDoneDto(
                            message.Routing,
                            false,
                            null
                        ), ct);
                });

            await Sender.Send_BusInvokeRequestAck_ToFabricAsync(
                new BusInvokeRequestAckDto(
                    message.Routing,
                    true,
                    false,
                    null),
                ct);
        }
        catch (TaskCanceledException ex)
        {
            message.Dispose();
            Logger.LogError(ex, "Task was cancelled");
            await Sender.Send_BusInvokeRequestAck_ToFabricAsync(
                new BusInvokeRequestAckDto(
                    message.Routing,
                    false,
                    true,
                    new ExceptionDto(ex)),
                ct);
        }
        catch (Exception ex)
        {
            message.Dispose();
            Logger.LogError(ex, "Receive_BusInvokeRequest_FromFabricAsync");
            await Sender.Send_BusInvokeRequestAck_ToFabricAsync(
                new BusInvokeRequestAckDto(
                    message.Routing,
                    false,
                    false,
                    new ExceptionDto(ex)),
                ct);
        }
    }
    private void Receive_BusInvokeRequestCancelled_FromFabricAsync(BusInvokeRequestCancelledDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_FabricInvokeRequestCancelled_FromFabricAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

        if (BusReceivedTimeouts.TryRemove(message.Routing.RequestId, out var cts))
            cts.Cancel();
    }
    private void Receive_BusInvokeRequestAck_FromFabricAsync(BusInvokeRequestAckDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_BusInvokeRequestAck_FromFabricAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

        if (BusReceivedTimeouts.TryGetValue(message.Routing.RequestId, out var timeout))
            timeout.CancelAfter(message.Routing.Timeout);

        if (PendingBusInvokeRequestAcks.TryRemove(message.Routing, out var completion))
        {
            if (message.Cancelled)
                completion.SetCanceled(connectionLifecycleCt);
            else if (message.Exception != null)
                completion.SetException(new RemoteException(message.Exception));
            else
                completion.SetResult(message);
        }
    }
    private async Task Receive_BusInvokeRequestDone_FromFabricAsync(BusInvokeRequestDoneDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_BusInvokeRequestDone_FromFabricAsync({RequestId}, {ServiceId}, {MethodId})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId);

        if (BusReceivedTimeouts.TryRemove(message.Routing.RequestId, out var handler))
            handler.Dispose();

        if (PendingBusInvokeRequestDones.TryRemove(message.Routing, out var completion))
        {
            if (message.Cancelled)
                completion.SetCanceled(connectionLifecycleCt);
            else if (message.Exception != null)
                completion.SetException(new RemoteException(message.Exception));
            else
                completion.SetResult(message);
        }
    }

    private async Task Receive_BusStreamingRequest_FromFabricAsync(BusStreamingRequestDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_BusStreamingRequest_FromFabricAsync({RequestId}, {ServiceId}, {MethodId}, {index})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId, message.ArgumentIndex);

        CancellationTokenSourceDispose? timeoutCts = null;
        if (BusReceivedTimeouts.TryGetValue(message.Routing.RequestId, out var timeout))
        {
            timeout.CancelAfter(message.Routing.Timeout);
            timeoutCts = timeout;
        }
        if (BusSenderTimeouts.TryGetValue(message.Routing.RequestId, out var timeout2))
        {
            timeout2.CancelAfter(message.Routing.Timeout);
            timeoutCts = timeout2;
        }
        if (timeoutCts == null)
            Logger.LogError("cannot find timeout");

        var ct = timeoutCts?.Token ?? connectionLifecycleCt;
        if (!ct.IsCancellationRequested && BusStreamingRequestHandlers.TryGetValue(new(message.Routing.RequestId, message.ArgumentIndex), out var handler))
        {
            try
            {
                var response = await handler.Invoke(message.StreamId, message.Cancelled, ct);
                try
                {
                    await Sender.Send_BusStreamingResponse_ToFabricAsync(response.Response, ct);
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
            catch (Exception ex)
            {
                Logger.LogError(ex, "Receive_BusStreamingRequest_FromFabricAsync INVOKE({message})", message);
            }
        }
        else
        {
            await Sender.Send_BusStreamingResponse_ToFabricAsync(
                new BusStreamingResponseDto(
                    message.Routing,
                    message.ArgumentIndex,
                    message.StreamId,
                    true,
                    false,
                    new ExceptionDto("The task was cancelled", null, Environment.StackTrace),
                    PooledBuffer.Empty),
                ct);
        }
    }
    private void Receive_BusStreamingResponse_FromFabricAsync(BusStreamingResponseDto message, CancellationToken connectionLifecycleCt)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now} Receive_BusStreamingResponse_FromFabricAsync({RequestId}, {ServiceId}, {MethodId}, {index})", DateTime.Now.ToString("HH:mm:ss.fff"), message.Routing.RequestId, message.Routing.ServiceId, message.Routing.MethodId, message.ArgumentIndex);

        CancellationTokenSourceDispose? timeoutCts = null;
        if (BusReceivedTimeouts.TryGetValue(message.Routing.RequestId, out var timeout))
        {
            timeout.CancelAfter(message.Routing.Timeout);
            timeoutCts = timeout;
        }
        if (BusSenderTimeouts.TryGetValue(message.Routing.RequestId, out var timeout2))
        {
            timeout2.CancelAfter(message.Routing.Timeout);
            timeoutCts = timeout2;
        }
        if (timeoutCts == null)
            Logger.LogError("cannot find timeout");

        var ct = timeoutCts?.Token ?? connectionLifecycleCt; // 1016

        var key = new RequestArgumentIndexStreamDto(message.Routing.RequestId, message.ArgumentIndex, message.StreamId);
        if (BusStreamingResponseHandlers.TryGetValue(key, out var responseHandler))
        {
            responseHandler.Invoke(new StreamingHandler(message.IsCompleted, message.IsCancelled, message.Exception, message.BinaryData));
        }
        else
        {
            message.Dispose();
        }
    }

    #endregion

    #region Calls vanuit code

    public void RegisterTimeout(BusRoutingDto routing, CancellationTokenSourceDispose cts)
    {
        if (BusSenderTimeouts.TryAdd(routing.RequestId, cts) == false)
        {
            Logger.LogError("RegisterTimeout cannot all timeout");
        }
    }
    public void UnRegisterTimeout(BusRoutingDto routing, CancellationTokenSourceDispose cts)
    {
        BusSenderTimeouts.TryRemove(routing.RequestId, out _);
    }

    public IAsyncEnumerable<T> RegisterBusRemoteAsyncEnumerableArgument<T>(BusRoutingDto routing, int argumentIndex, Func<PooledBuffer, T> deserializer, CancellationTokenSourceDispose timeoutCts)
    {
        return new RemoteAsyncEnumerable<T>(
            timeoutCts: timeoutCts,
            construct: (StreamId streamId, IRemoteAsyncEnumerator<T> enumerator, CancellationToken ct) =>
            {
                var key = new RequestArgumentIndexStreamDto(routing.RequestId, argumentIndex, streamId);
                BusStreamingResponseHandlers.TryAdd(key, message =>
                {
                    using (message)
                    {
                        if (message.IsCancelled)
                        {
                            enumerator.Complete(new TaskCanceledException(message.Exception?.Message));
                            return;
                        }

                        if (message.Exception != null)
                        {
                            enumerator.Complete(new RemoteException(message.Exception));
                            return;
                        }

                        if (message.IsCompleted)
                        {
                            enumerator.Complete();
                            return;
                        }

                        try
                        {
                            enumerator.Push(deserializer.Invoke(message.BinaryData));
                        }
                        catch (Exception ex)
                        {
                            Logger.LogError("Exception in Remote Bus AsyncEnumerable {argIndex}, routing: {routing}", argumentIndex, routing);
                            enumerator.Complete(ex);
                        }
                    }
                });
            },

            requestNext: (StreamId streamId, IRemoteAsyncEnumerator<T> enumerator, CancellationToken ct) =>
            {
                return Sender.Send_BusStreamingRequest_ToFabricAsync(
                    new(routing,
                    argumentIndex,
                    streamId,
                    false),
                    ct);
            },

            cancelled: (StreamId streamId, IRemoteAsyncEnumerator<T> enumerator) =>
            {
                return Sender.Send_BusStreamingRequest_ToFabricAsync(
                    new(routing,
                    argumentIndex,
                    streamId,
                    true),
                    default);
            },

            dispose: (StreamId streamId) =>
            {
                var key = new RequestArgumentIndexStreamDto(routing.RequestId, argumentIndex, streamId);
                BusStreamingResponseHandlers.TryRemove(key, out _);
            });
    }

    private void RegisterBusAsyncEnumerableArgumentByte(BusRoutingDto routing, int argumentIndex, IAsyncEnumerable<PooledBuffer> source, CancellationTokenSourceDispose timeoutCts, Func<Task> onDone)
    {
        BusStreamingRequestHandlers.TryAdd(new(routing.RequestId, argumentIndex), new BusAsyncEnumerableRegistration<PooledBuffer>(async (
            ConcurrentDictionary<StreamId, BusAsyncEnumerableRegistrationInstance<PooledBuffer>> activeStreams,
            StreamId streamId,
            bool cancelled,
            CancellationToken ct) =>
        {
            var stream = activeStreams.GetOrAdd(
                streamId,
                _ =>
                {
                    var cts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token);
                    return new BusAsyncEnumerableRegistrationInstance<PooledBuffer>(
                        source.GetAsyncEnumerator(cts.Token),
                        new SemaphoreSlim(1, 1),
                        cts);
                });

            var entered = false;
            async Task Cleanup(Exception? ex = null)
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

                var hasNext = !cancelled && !stream.IsDisposed && await stream.enumerator.MoveNextAsync();

                var response = new BusStreamingResponseDto(
                    routing,
                    argumentIndex,
                    streamId,
                    !hasNext,
                    cancelled,
                    null,
                    hasNext ? stream.enumerator.Current : PooledBuffer.Empty);

                if (!hasNext)
                    await Cleanup();

                return new BusAsyncEnumerableRegistrationResponse(response, hasNext ? null : onDone);
            }
            catch (OperationCanceledException ex) when (
                ct.IsCancellationRequested ||
                timeoutCts.IsCancellationRequested)
            {
                Logger.LogError("Exception in Remote Bus AsyncEnumerable {argIndex}, routing: {routing}", argumentIndex, routing);

                await Cleanup(ex);

                return new BusAsyncEnumerableRegistrationResponse(
                    new BusStreamingResponseDto(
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
                Logger.LogError("Exception in Remote Bus AsyncEnumerable {argIndex}, routing: {routing}", argumentIndex, routing);

                await Cleanup(ex);

                return new BusAsyncEnumerableRegistrationResponse(
                    new BusStreamingResponseDto(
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
        }));
    }
    public void RegisterBusAsyncEnumerableArgument<T>(BusRoutingDto routing, int argumentIndex, IAsyncEnumerable<T> source, Func<T, PooledBuffer> serializer, CancellationTokenSourceDispose timeoutCts)
    {
        BusStreamingRequestHandlers.TryAdd(new(routing.RequestId, argumentIndex), new BusAsyncEnumerableRegistration<T>(async (
            ConcurrentDictionary<StreamId, BusAsyncEnumerableRegistrationInstance<T>> activeStreams,
            StreamId streamId,
            bool cancelled,
            CancellationToken ct) =>
        {
            var stream = activeStreams.GetOrAdd(
                streamId,
                _ =>
                {
                    var cts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token);
                    return new BusAsyncEnumerableRegistrationInstance<T>(
                        source.GetAsyncEnumerator(cts.Token),
                        new SemaphoreSlim(1, 1),
                        cts);
                });
            var entered = false;

            async Task Cleanup(Exception? ex = null)
            {
                stream.TryRemoveFrom(activeStreams, streamId);
                await stream.DisposeAsync(entered);
            }

            try
            {
                await stream.gate.WaitAsync(ct);
                entered = true;

                var hasNext = !cancelled && !stream.IsDisposed && await stream.enumerator.MoveNextAsync();

                var response = new BusStreamingResponseDto(
                    routing,
                    argumentIndex,
                    streamId,
                    !hasNext,
                    cancelled,
                    null,
                    hasNext ? serializer(stream.enumerator.Current) : PooledBuffer.Empty);

                if (!hasNext)
                    await Cleanup();

                return new BusAsyncEnumerableRegistrationResponse(response, null);
            }
            catch (OperationCanceledException ex) when (
                ct.IsCancellationRequested ||
                timeoutCts.IsCancellationRequested)
            {
                Logger.LogError("Exception in Remote Bus AsyncEnumerable {argIndex}, routing: {routing}", argumentIndex, routing);

                await Cleanup(ex);

                return new BusAsyncEnumerableRegistrationResponse(
                    new BusStreamingResponseDto(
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
                Logger.LogError("Exception in Remote Bus AsyncEnumerable {argIndex}, routing: {routing}", argumentIndex, routing);

                await Cleanup(ex);

                return new BusAsyncEnumerableRegistrationResponse(
                    new BusStreamingResponseDto(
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
        }));
    }
    public async Task UnRegisterBusAsyncEnumerableArgument(BusRoutingDto routing, int argumentIndex)
    {
        if (BusStreamingRequestHandlers.TryRemove(new(routing.RequestId, argumentIndex), out var registration))
        {
            await registration.DisposeAsync();
        }
    }

    public RemoteAsyncEnumerable<PooledBuffer> RegisterBusRemoteAsyncEnumerableArgumentByte(BusRoutingDto routing, int argumentIndex, CancellationTokenSourceDispose timeoutCts)
    {
        return new RemoteAsyncEnumerable<PooledBuffer>(
            timeoutCts: timeoutCts,
            construct: (streamId, enumerator, ct) =>
            {
                var key = new RequestArgumentIndexStreamDto(routing.RequestId, argumentIndex, streamId);
                BusStreamingResponseHandlers.TryAdd(key, message =>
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
                return Sender.Send_BusStreamingRequest_ToFabricAsync(
                    new BusStreamingRequestDto(
                        routing,
                        argumentIndex,
                        streamId,
                        false),
                    ct);
            },

            cancelled: (streamId, enumerator) =>
            {
                return Sender.Send_BusStreamingRequest_ToFabricAsync(
                    new BusStreamingRequestDto(
                        routing,
                        argumentIndex,
                        streamId,
                        true),
                    default);
            },

            dispose: streamId =>
            {
                var key = new RequestArgumentIndexStreamDto(routing.RequestId, argumentIndex, streamId);
                BusStreamingResponseHandlers.TryRemove(key, out _);
            });
    }

    // Request cancellation is scoped to the original connection. A new
    // connection restores subscriptions, not requests from an old socket.
    private void RegisterRemoteCancellation(
        CancellationTokenSourceDispose timeout, CancellationToken connectionToken,
        BusRoutingDto routing, Func<CancellationToken, Task> sendCancellation)
    {
        timeout.Register(async () =>
        {
            if (connectionToken.IsCancellationRequested)
                return;

            try
            {
                await sendCancellation(connectionToken);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                Logger.LogDebug(ex, "Fabric disconnected while cancelling request {RequestId}", routing.RequestId);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Could not cancel Fabric request {RequestId}", routing.RequestId);
            }
        });
    }

    public async Task SendFireAndForgetAsync(IBaseBusConnection baseBusConnection, BusSendRequestDto request, CancellationToken ct)
    {
        if (request.Routing.deliveryMode == global::gAPI.Core.Enums.DeliveryMode.Persistent) throw new InvalidOperationException("Persistent delivery requires Task.");
        if (LifeCycleCt == null)
            throw new Exception("BusFabric not initilazed");

        await Sender.Send_BusSendAndForgetRequest_ToFabricAsync(request, ct);
    }
    public async Task SendAsync(IBaseBusConnection baseBusConnection, BusSendRequestDto request, CancellationTokenSourceDispose timeoutCts)
    {
        if (request.Routing.deliveryMode == global::gAPI.Core.Enums.DeliveryMode.Persistent && request.Routing.To != global::gAPI.Core.Enums.BusToChoice.ToAny) throw new InvalidOperationException("Persistent delivery requires ToAny.");
        var ct = timeoutCts.Token;

        var completion = new TaskCompletionSource<BusSendRequestDoneDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (PendingBusSendRequestDones.TryAdd(request.Routing, completion) == false)
        {
            Logger.LogError("Cannot add completion");
            throw new Exception("Cannot add completion");
        }

        timeoutCts.RegisterDispose(async () =>
        {
            PendingBusSendRequestDones.TryRemove(request.Routing, out _);
        });

        var connectionToken = GetConnectionCancellation();
        await Sender.Send_BusSendRequest_ToFabricAsync(request, ct);
        timeoutCts.CancelAfter(request.Routing.Timeout);

        if (request.Routing.deliveryMode != global::gAPI.Core.Enums.DeliveryMode.Persistent)
            RegisterRemoteCancellation(timeoutCts, connectionToken, request.Routing, token =>
                Sender.Send_BusSendCancelled_ToFabricAsync(new(request.Routing, "Task is cancelled"), token));

        var message = await completion.Task.WaitAsync(timeoutCts.Token);

        if (message.Exception != null)
            throw new RemoteException(message.Exception);
    }
    public async IAsyncEnumerable<PooledBuffer> InvokeAsync(IBaseBusConnection baseBusConnection, BusInvokeRequestDto request, CancellationTokenSourceDispose timeoutCts, [EnumeratorCancellation] CancellationToken ct)
    {
        if (request.Routing.deliveryMode == global::gAPI.Core.Enums.DeliveryMode.Persistent) throw new InvalidOperationException("Persistent delivery cannot stream or return a value.");
        var completion = new TaskCompletionSource<BusInvokeRequestAckDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (PendingBusInvokeRequestAcks.TryAdd(request.Routing, completion) == false)
        {
            Logger.LogError("Cannot add completion");
            throw new Exception("Cannot add completion");
        }

        var completion2 = new TaskCompletionSource<BusInvokeRequestDoneDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (PendingBusInvokeRequestDones.TryAdd(request.Routing, completion2) == false)
        {
            Logger.LogError("Cannot add completion");
            throw new Exception("Cannot add completion");
        }

        try
        {
            var connectionToken = GetConnectionCancellation();
            await Sender.Send_BusInvokeRequest_ToFabricAsync(request, ct);
            request.Dispose();
            timeoutCts.CancelAfter(request.Routing.Timeout);

            RegisterRemoteCancellation(timeoutCts, connectionToken, request.Routing, token =>
                Sender.Send_BusInvokeRequestCancelled_ToFabricAsync(new(request.Routing, "Task is cancelled"), token));

            var response = await completion.Task.WaitAsync(request.Routing.Timeout, ct);

            if (response.EnumeratorCreated == false)
                yield break;

            var enumerable = RegisterBusRemoteAsyncEnumerableArgumentByte(request.Routing, -1, timeoutCts);
            await foreach (var item in enumerable.WithCancellation(ct))
            {
                timeoutCts.CancelAfter(request.Routing.Timeout);
                yield return item;
            }

            var response2 = await completion2.Task.WaitAsync(request.Routing.Timeout, ct);
        }
        finally
        {
            PendingBusInvokeRequestAcks.TryRemove(request.Routing, out _);
            PendingBusInvokeRequestDones.TryRemove(request.Routing, out _);
        }
    }

    #endregion

    public async ValueTask DisposeAsync()
    {
        if (Logger.IsEnabled(LogLevel.Information))
        {
            Logger.LogInformation(
                "Closing BusFabricClient {Id}",
                FabricConnectionId);
        }
        try
        {
            await Gated_DisconnectAsync();
        }
        catch
        {

        }
        if (ConnectedCts != null)
        {
            await ConnectedCts.CancelAsync();
            ConnectedCts.Dispose();
        }
    }

}