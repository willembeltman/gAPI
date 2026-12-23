using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using gAPI.Core.Dtos;
using gAPI.Core.Enums;
using gAPI.Core.Helpers;
using gAPI.Core.Ids;
using gAPI.Core.Interfaces;
using gAPI.Core.Server.Config;
using gAPI.Core.Server.Dtos;
using gAPI.Core.Server.Helpers;
using gAPI.Core.Server.Interfaces;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace gAPI.Core.ServiceBus.AzureServiceBus;

public abstract class AzureBaseBusConnection(
#pragma warning disable CS9113 // Parameter is unread.
    IHostApplicationLifetime appLifetime,
#pragma warning restore CS9113 // Parameter is unread.
    ILoggerFactory loggerFactory,
    ServiceBusConfig config)
    : IBaseBusConnection
    , IAsyncDisposable
{
    private const string MessageTypeKey = "gapi-message-type";
    private const string SendAndForgetRequestType = "send-and-forget-request";
    private const string SendAndForgetRequestCancelledType = "send-and-forget-cancelled-request";
    private const string SendRequestType = "send-request";
    private const string PersistentSendRequestType = "persistent-send-request";
    private const string SendRequestCancelledType = "send-request-cancelled";
    private const string SendRequestAckType = "send-ack";
    private const string InvokeRequestType = "invoke-request";
    private const string InvokeRequestCancelledType = "invoke-request-cancelled";
    private const string InvokeRequestAckType = "invoke-ack";
    private const string InvokeRequestDoneType = "invoke-done";
    private const string TargetKey = "gapi-target";
    private const string StreamingRequestType = "streaming-request";
    private const string StreamingResponseType = "streaming-response";

    private readonly ILogger<AzureBaseBusConnection> Logger = loggerFactory.CreateLogger<AzureBaseBusConnection>();
    public ServiceBusConfig Config { get; } = config;

    private readonly ConcurrentDictionary<RequestArgumentIndexStreamDto, Action<BusStreamingResponseDto>> StreamingResponseHandlers = [];
    private readonly ConcurrentDictionary<RequestArgumentIndexDto, IBusAsyncEnumerableRegistration> StreamingRequestHandlers = [];
    private readonly ConcurrentDictionary<ServiceId, ServiceConsumerProcessorRegistration> ServiceConsumers = [];
    private readonly ConcurrentDictionary<RequestId, CancellationTokenSourceDispose> _activeRequests = [];

    private readonly SemaphoreSlim SubscriptionLock = new(1, 1);
    private readonly SemaphoreSlim ConnectionLock = new(1, 1);
    private readonly CancellationTokenSource _lifetimeCts = new();

    private ServiceBusClient? _client;
    private ServiceBusAdministrationClient? _adminClient;
    private readonly ConcurrentDictionary<string, Lazy<ServiceBusSender>> ServiceSenders = new();
    private ServiceBusProcessor? _streamingRequestProcessor;
    private ServiceBusProcessor? _streamingResponseProcessor;
    private string StreamingRequestQueue => $"q.gapi.stream.request.{BusConnectionId}";
    private string StreamingResponseQueue => $"q.gapi.stream.response.{BusConnectionId}";
    private readonly object StartLock = new();
    private Task? StartTask;

    public bool Initialized { get; private set; }
    public BusConnectionId BusConnectionId { get; private set; } = BusConnectionId.New();

    public virtual Task OnDisconnectedAsync(CancellationToken ct) => Task.CompletedTask;
    public virtual Task OnRestoreSubscriptionsAsync(CancellationToken ct) => Task.CompletedTask;
    public abstract Task Send_FireAndForgetRequest_ToServiceAsync(BusSendRequestDto sendRequest, CancellationToken ct);
    public abstract Task Send_SendRequest_ToServiceAsync(BusSendRequestDto sendRequest, CancellationTokenSourceDispose timeoutCts);
    public abstract IAsyncEnumerable<PooledBuffer> Send_InvokeRequest_ToServiceAsync(BusInvokeRequestDto invokeRequest, CancellationTokenSourceDispose timeoutCts, CancellationToken ct);

    public void Start(CancellationToken ct)
    {
        lock (StartLock) StartTask ??= StartConnectionAsync(ct);
    }
    private async Task StartConnectionAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetimeCts.Token);
        try { await WaitForConnectionAsync(linked.Token); }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
    }
    public async Task WaitForConnectionAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await TryConnectAsync(ct); if (Initialized) return; }
            catch (Exception ex) when (!ct.IsCancellationRequested) { Logger.LogWarning(ex, "Azure Service Bus connection unavailable; retrying."); }
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
        ct.ThrowIfCancellationRequested();
    }
    public async Task TryConnectAsync(CancellationToken ct)
    {
        if (Initialized) return;

        await ConnectionLock.WaitAsync(ct);
        try
        {
            if (Initialized) return;

            _client = new ServiceBusClient(Config.ConnectionString);
            _adminClient = new ServiceBusAdministrationClient(GetAdministrationConnectionString(Config.ConnectionString));
            // Requests and responses require separate processors; a bidirectional stream can wait for an input response.
            await EnsureQueueExistsAsync(StreamingRequestQueue, ct);
            await EnsureQueueExistsAsync(StreamingResponseQueue, ct);
            _streamingRequestProcessor = await StartQueueProcessorAsync(StreamingRequestQueue, ProcessStreamingMessageAsync, ct);
            _streamingResponseProcessor = await StartQueueProcessorAsync(StreamingResponseQueue, ProcessStreamingMessageAsync, ct);
            Initialized = true;
        }
        finally
        {
            ConnectionLock.Release();
        }
    }

    private static string GetAdministrationConnectionString(string connectionString)
    {
        var parts = connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries);
        if (!parts.Any(p => p.Equals("UseDevelopmentEmulator=true", StringComparison.OrdinalIgnoreCase))) return connectionString;
        return string.Join(';', parts.Select(part => part.StartsWith("Endpoint=", StringComparison.OrdinalIgnoreCase)
            ? "Endpoint=" + new UriBuilder(part[9..]) { Port = 5300 }.Uri.AbsoluteUri
            : part)) + ";";
    }
    private static string Target(BusRoutingDto routing) => routing.To switch
    {
        BusToChoice.ToAll => "all",
        BusToChoice.ToBusConnection => $"connection.{routing.ToBusConnectionId}",
        BusToChoice.ToServiceSubscription => $"subscription.{routing.ToServiceSubscriptionId}",
        _ => "any"
    };
    public async Task SendFireAndForgetAsync(BusRoutingDto routing, PooledBuffer data, CancellationToken ct)
    {
        if (routing.deliveryMode == DeliveryMode.Persistent) throw new InvalidOperationException("Persistent delivery requires Task.");
        await WaitForConnectionAsync(ct);

        var sendrequest = new BusSendRequestDto(routing, data);
        var payload = CreateSendRequestData(sendrequest);

        var message = new ServiceBusMessage(payload) { Subject = routing.ServiceId.ToString() };
        message.ApplicationProperties[MessageTypeKey] = SendAndForgetRequestType;
        message.ApplicationProperties[TargetKey] = Target(routing);

        var targetTopic = $"top.{routing.ServiceId}";
        await EnsureTopicExistsAsync(targetTopic, ct);

        var sender = ServiceSenders.GetOrAdd(targetTopic, topic => new Lazy<ServiceBusSender>(() => _client!.CreateSender(topic))).Value;
        await sender.SendMessageAsync(message, ct);

        ct.Register(async () =>
        {
            try
            {
                var sendrequestcancelled = new BusSendRequestCancelledDto(routing, "Canceled");
                var cancelPayload = CreateSendRequestCancelledData(sendrequestcancelled);
                var cancelMessage = new ServiceBusMessage(cancelPayload) { Subject = routing.ServiceId.ToString() };
                cancelMessage.ApplicationProperties[MessageTypeKey] = SendAndForgetRequestCancelledType;
                cancelMessage.ApplicationProperties[TargetKey] = Target(routing);

                await sender.SendMessageAsync(cancelMessage, CancellationToken.None);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Failed to send cancellation message");
            }
        });
    }
    private async Task PublishPersistentAsync(BusRoutingDto routing, PooledBuffer data, CancellationToken ct)
    {
        if (routing.To != BusToChoice.ToAny)
            throw new InvalidOperationException("Persistent delivery requires ToAny.");
        await WaitForConnectionAsync(ct);
        var topic = $"top.{routing.ServiceId}";
        await EnsureTopicExistsAsync(topic, ct);
        await EnsureSubscriptionAsync(topic, "any", "any", false, ct);
        var message = new ServiceBusMessage(CreateSendRequestData(new BusSendRequestDto(routing, data)))
        {
            Subject = routing.ServiceId.Value,
            MessageId = routing.RequestId.Value
        };
        message.ApplicationProperties[MessageTypeKey] = PersistentSendRequestType;
        message.ApplicationProperties[TargetKey] = "any";
        var sender = ServiceSenders.GetOrAdd(topic, name => new Lazy<ServiceBusSender>(() => _client!.CreateSender(name))).Value;
        await sender.SendMessageAsync(message, ct);
    }

    public async Task SendAsync(BusRoutingDto routing, PooledBuffer data, CancellationTokenSourceDispose timeoutCts)
    {
        if (routing.deliveryMode == DeliveryMode.Persistent)
        {
            await PublishPersistentAsync(routing, data, timeoutCts.Token);
            return;
        }
        if (routing.To == BusToChoice.ToAll)
        {
            throw new NotSupportedException("Streaming or synchronous RPC calls via ToAll are not supported on the Service Bus. Use ToAny instead.");
        }

        var ct = timeoutCts.Token;
        await WaitForConnectionAsync(ct);

        var correlationId = routing.RequestId.ToString();
        var replyTopic = $"q.gapi.reply.{routing.RequestId}";
        await EnsureQueueExistsAsync(replyTopic, ct);

        var ackCompletion = new TaskCompletionSource<BusSendRequestDoneDto>(TaskCreationOptions.RunContinuationsAsynchronously);

        var sessionProcessor = _client!.CreateProcessor(replyTopic, new ServiceBusProcessorOptions { AutoCompleteMessages = false });

        sessionProcessor.ProcessMessageAsync += async args =>
        {
            if (args.Message.CorrelationId == correlationId && args.Message.ApplicationProperties.TryGetValue(MessageTypeKey, out var type) && (string)type == SendRequestAckType)
            {
                try
                {
                    var offset = 0;
                    var ack = BusSendRequestDoneDtoSpanSerializer.ReadBusSendRequestDoneDto(args.Message.Body.ToArray().AsSpan(), ref offset, Config.MaxPackageSize ?? 512 * 1024);
                    ackCompletion.TrySetResult(ack);
                    await args.CompleteMessageAsync(args.Message);
                }
                catch (Exception ex) { ackCompletion.TrySetException(ex); }
            }
        };
        sessionProcessor.ProcessErrorAsync += ProcessErrorAsync;
        await sessionProcessor.StartProcessingAsync(ct);

        try
        {
            await PublishAsync(routing, data, isInvoke: false, ct, replyTo: replyTopic, correlationId: correlationId);
            timeoutCts.CancelAfter(routing.Timeout);
            var message = await ackCompletion.Task.WaitAsync(routing.Timeout, ct);

            if (message.Exception != null) throw new RemoteException(message.Exception);
        }
        finally
        {
            await sessionProcessor.StopProcessingAsync(CancellationToken.None);
            await sessionProcessor.DisposeAsync();
            await _adminClient!.DeleteQueueAsync(replyTopic, CancellationToken.None);
        }
    }
    public async IAsyncEnumerable<PooledBuffer> InvokeAsync(BusRoutingDto routing, PooledBuffer data, CancellationTokenSourceDispose timeoutCts, [EnumeratorCancellation] CancellationToken ct)
    {
        if (routing.deliveryMode == DeliveryMode.Persistent) throw new InvalidOperationException("Persistent delivery cannot stream or return a value.");
        if (routing.To == BusToChoice.ToAll)
        {
            throw new NotSupportedException("Streaming or synchronous RPC calls via ToAll are not supported on the Service Bus. Use ToAny instead.");
        }

        //var ct = timeoutCts.Token;
        await WaitForConnectionAsync(ct);

        var correlationId = routing.RequestId.ToString();
        var replyTopic = $"q.gapi.reply.{routing.RequestId}";
        await EnsureQueueExistsAsync(replyTopic, ct);
        var ackCompletion = new TaskCompletionSource<BusInvokeRequestAckDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sessionProcessor = _client!.CreateProcessor(replyTopic, new ServiceBusProcessorOptions { AutoCompleteMessages = false });
        sessionProcessor.ProcessMessageAsync += async args =>
        {
            timeoutCts.CancelAfter(routing.Timeout);
            if (args.Message.CorrelationId == correlationId && args.Message.ApplicationProperties.TryGetValue(MessageTypeKey, out var type) && (string)type == InvokeRequestAckType)
            {
                try
                {
                    var offset = 0;
                    var ack = BusInvokeRequestAckDtoSpanSerializer.ReadBusInvokeRequestAckDto(args.Message.Body.ToArray().AsSpan(), ref offset, Config.MaxPackageSize ?? 512 * 1024);
                    if (ack != null) ackCompletion.TrySetResult(ack);
                    await args.CompleteMessageAsync(args.Message);
                }
                catch (Exception ex) { ackCompletion.TrySetException(ex); }
            }
            else if (args.Message.CorrelationId == correlationId && args.Message.ApplicationProperties.TryGetValue(MessageTypeKey, out var doneType) && (string)doneType == InvokeRequestDoneType)
            {
                var offset = 0;
                var done = BusInvokeRequestDoneDtoSpanSerializer.ReadBusInvokeRequestDoneDto(args.Message.Body.ToArray(), ref offset, Config.MaxPackageSize ?? 512 * 1024);
                if (done.Exception != null) ackCompletion.TrySetException(new RemoteException(done.Exception));
                else ackCompletion.TrySetCanceled(ct);
                await args.CompleteMessageAsync(args.Message);
            }
        };
        sessionProcessor.ProcessErrorAsync += ProcessErrorAsync;
        await sessionProcessor.StartProcessingAsync(ct);
        try
        {
            await PublishAsync(routing, data, isInvoke: true, ct, replyTo: replyTopic, correlationId: correlationId);
            timeoutCts.CancelAfter(routing.Timeout);
            var ackResult = await ackCompletion.Task.WaitAsync(routing.Timeout, ct);

            var streamId = StreamId.New();
            var argumentIndex = -1;
            var responseKey = new RequestArgumentIndexStreamDto(ackResult.Routing.RequestId, argumentIndex, streamId);
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var responseCompletion = new TaskCompletionSource<BusStreamingResponseDto>(TaskCreationOptions.RunContinuationsAsynchronously);
                    StreamingResponseHandlers[responseKey] = response => responseCompletion.TrySetResult(response);
                    await SendStreamingRequestAsync(ackResult.Routing, argumentIndex, streamId, cancelled: false, ct);
                    timeoutCts.CancelAfter(routing.Timeout);
                    var message = await responseCompletion.Task.WaitAsync(routing.Timeout, ct);
                    if (message.Exception != null) throw new RemoteException(message.Exception);
                    if (message.IsCompleted) break;
                    yield return message.BinaryData;
                }
            }
            finally
            {
                StreamingResponseHandlers.TryRemove(responseKey, out _);
            }
        }
        finally
        {
            await sessionProcessor.StopProcessingAsync(CancellationToken.None);
            await sessionProcessor.DisposeAsync();
            await _adminClient!.DeleteQueueAsync(replyTopic, CancellationToken.None);
        }
    }

    private async Task SendStreamingRequestAsync(BusRoutingDto routing, int argumentIndex, StreamId streamId, bool cancelled, CancellationToken ct)
    {
        if (!Initialized) throw new InvalidOperationException("Bus connection is not initialized. Call TryConnectAsync first.");
        var request = new BusStreamingRequestDto(routing, argumentIndex, streamId, cancelled);
        byte[] data = CreateStreamingRequestData(request);
        var message = new ServiceBusMessage(data)
        {
            ReplyTo = StreamingResponseQueue
        };
        message.ApplicationProperties[MessageTypeKey] = StreamingRequestType;
        await using var sender = _client!.CreateSender($"q.gapi.stream.request.{routing.FromBusConnectionId}");
        await sender.SendMessageAsync(message, ct);
    }
    private async Task PublishAsync(BusRoutingDto routing, PooledBuffer data, bool isInvoke, CancellationToken ct, string? replyTo = null, string? correlationId = null)
    {
        if (!Initialized) throw new InvalidOperationException("Bus connection is not initialized. Call TryConnectAsync first.");
        byte[] payload = isInvoke ? CreateInvokeRequestData(new BusInvokeRequestDto(routing, data)) : CreateSendRequestData(new BusSendRequestDto(routing, data));
        var message = new ServiceBusMessage(payload)
        {
            CorrelationId = correlationId,
            ReplyTo = replyTo,
            Subject = routing.ServiceId.ToString()
        };
        message.ApplicationProperties[MessageTypeKey] = isInvoke ? InvokeRequestType : SendRequestType;
        message.ApplicationProperties[TargetKey] = Target(routing);
        var targetTopic = $"top.{routing.ServiceId}";
        await EnsureTopicExistsAsync(targetTopic, ct);
        var sender = ServiceSenders.GetOrAdd(targetTopic, topic => new Lazy<ServiceBusSender>(() => _client!.CreateSender(topic))).Value;
        await sender.SendMessageAsync(message, ct);
        ct.Register(async () =>
        {
            try
            {
                byte[] cancelPayload = isInvoke ? CreateInvokeRequestCancelledData(new BusInvokeRequestCancelledDto(routing, "Canceled")) : CreateSendRequestCancelledData(new BusSendRequestCancelledDto(routing, "Canceled"));
                var cancelMessage = new ServiceBusMessage(cancelPayload) { CorrelationId = correlationId, Subject = routing.ServiceId.ToString() };
                cancelMessage.ApplicationProperties[MessageTypeKey] = isInvoke ? InvokeRequestCancelledType : SendRequestCancelledType;
                cancelMessage.ApplicationProperties[TargetKey] = Target(routing);
                await sender.SendMessageAsync(cancelMessage, CancellationToken.None);
            }
            catch (Exception ex) { Logger.LogError(ex, "Failed to send cancellation message"); }
        });
    }

    protected async Task SendSubscribeAsync(object service, ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct)
    {
        await WaitForConnectionAsync(ct);
        await SubscriptionLock.WaitAsync(ct);
        try
        {
            var topic = $"top.{serviceId}";
            var connectionSub = $"conn.{BusConnectionId}";
            await EnsureTopicExistsAsync(topic, ct);
            if (!ServiceConsumers.TryGetValue(serviceId, out var registration))
            {
                registration = new ServiceConsumerProcessorRegistration();
                await EnsureSubscriptionAsync(topic, "any", "any", false, ct);
                await EnsureSubscriptionAsync(topic, connectionSub, "all", true, ct);
                await EnsureRuleAsync(topic, connectionSub, "connection", $"connection.{BusConnectionId}", ct);
                registration.Processors.Add(await StartProcessorAsync(topic, "any", ct));
                registration.Processors.Add(await StartProcessorAsync(topic, connectionSub, ct));
                ServiceConsumers.TryAdd(serviceId, registration);
            }
            if (registration.Subscriptions.Add(subscriptionId))
                await EnsureRuleAsync(topic, connectionSub, $"s.{subscriptionId}", $"subscription.{subscriptionId}", ct);
        }
        finally { SubscriptionLock.Release(); }
        if (service is IBusServiceSubscription subscription) await subscription.OnSubscribedAsync(serviceId, subscriptionId, ct);
    }
    protected async Task SendUnsubscribeAsync(object service, ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct)
    {
        await SubscriptionLock.WaitAsync(ct);
        try
        {
            if (!ServiceConsumers.TryGetValue(serviceId, out var registration) || !registration.Subscriptions.Remove(subscriptionId)) return;
            var topic = $"top.{serviceId}";
            var connectionSub = $"conn.{BusConnectionId}";
            await _adminClient!.DeleteRuleAsync(topic, connectionSub, $"s.{subscriptionId}", ct);
            if (registration.Subscriptions.Count == 0)
            {
                ServiceConsumers.TryRemove(serviceId, out _);
                foreach (var proc in registration.Processors) await proc.CloseAsync(ct);
                await _adminClient.DeleteSubscriptionAsync(topic, connectionSub, ct);
            }
        }
        finally { SubscriptionLock.Release(); }
        if (service is IBusServiceSubscription subscription) await subscription.OnUnsubscribedAsync(serviceId, subscriptionId, ct);
    }
    private static CreateRuleOptions TargetRule(string name, string target) => new(name, new CorrelationRuleFilter { ApplicationProperties = { [TargetKey] = target } });
    private async Task EnsureSubscriptionAsync(string topic, string subscription, string target, bool temporary, CancellationToken ct)
    {
        if (await _adminClient!.SubscriptionExistsAsync(topic, subscription, ct)) return;
        var options = new CreateSubscriptionOptions(topic, subscription);
        if (temporary) options.AutoDeleteOnIdle = TimeSpan.FromMinutes(5);
        try { await _adminClient.CreateSubscriptionAsync(options, TargetRule("gapi", target), ct); }
        catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityAlreadyExists) { }
    }
    private async Task EnsureRuleAsync(string topic, string subscription, string name, string target, CancellationToken ct)
    {
        if (!await _adminClient!.RuleExistsAsync(topic, subscription, name, ct))
            await _adminClient.CreateRuleAsync(topic, subscription, TargetRule(name, target), ct);
    }
    private async Task<IProcessorHandle> StartProcessorAsync(string topic, string subscription, CancellationToken ct)
    {
        var p = _client!.CreateProcessor(topic, subscription, new ServiceBusProcessorOptions { AutoCompleteMessages = false });
        p.ProcessMessageAsync += async args => await HandleIncomingMessageAsync(args.Message,
            message => args.CompleteMessageAsync(message, args.CancellationToken),
            message => args.AbandonMessageAsync(message, null, args.CancellationToken), args.CancellationToken);
        p.ProcessErrorAsync += ProcessErrorAsync;
        await p.StartProcessingAsync(ct);
        return new StandardProcessorHandle(p);
    }
    private async Task<ServiceBusProcessor> StartQueueProcessorAsync(string queue, Func<ProcessMessageEventArgs, Task> handler, CancellationToken ct)
    {
        var p = _client!.CreateProcessor(queue, new ServiceBusProcessorOptions { AutoCompleteMessages = false });
        p.ProcessMessageAsync += handler;
        p.ProcessErrorAsync += ProcessErrorAsync;
        await p.StartProcessingAsync(ct);
        return p;
    }
    private async Task HandleIncomingMessageAsync(ServiceBusReceivedMessage message, Func<ServiceBusReceivedMessage, Task> completion, Func<ServiceBusReceivedMessage, Task> abandon, CancellationToken ct)
    {
        try
        {
            var body = message.Body.ToArray();
            if (!message.ApplicationProperties.TryGetValue(MessageTypeKey, out var typeObj) || typeObj is not string messageType) return;
            switch (messageType)
            {
                case SendAndForgetRequestType:
                    var offset1 = 0;
                    await HandleSendAndForgetRequest(BusSendRequestDtoSpanSerializer.ReadBusSendRequestDto(body, ref offset1, Config.MaxPackageSize ?? 512 * 1024), _lifetimeCts.Token);
                    break;
                case SendAndForgetRequestCancelledType:
                    var offset2 = 0;
                    await HandleSendAndForgetRequestCancelled(BusSendRequestCancelledDtoSpanSerializer.ReadBusSendRequestCancelledDto(body, ref offset2, Config.MaxPackageSize ?? 512 * 1024), _lifetimeCts.Token);
                    break;
                case PersistentSendRequestType:
                    var persistentOffset = 0;
                    using (var persistentRequest = BusSendRequestDtoSpanSerializer.ReadBusSendRequestDto(body, ref persistentOffset, Config.MaxPackageSize ?? 512 * 1024))
                    using (var persistentTimeout = new CancellationTokenSourceDispose(persistentRequest.Routing.Timeout, _lifetimeCts.Token))
                    {
                        await Send_SendRequest_ToServiceAsync(persistentRequest, persistentTimeout);
                        persistentTimeout.Token.ThrowIfCancellationRequested();
                    }
                    break;
                case SendRequestType:
                    var offset3 = 0;
                    if (string.IsNullOrWhiteSpace(message.ReplyTo) || string.IsNullOrWhiteSpace(message.CorrelationId)) throw new InvalidOperationException("Send request is missing ReplyTo or CorrelationId.");
                    await HandleSendRequestAsync(BusSendRequestDtoSpanSerializer.ReadBusSendRequestDto(body, ref offset3, Config.MaxPackageSize ?? 512 * 1024), message.ReplyTo, message.CorrelationId, _lifetimeCts.Token);
                    break;
                case SendRequestCancelledType:
                    var offset4 = 0;
                    await HandleSendRequestCancelled(BusSendRequestCancelledDtoSpanSerializer.ReadBusSendRequestCancelledDto(body, ref offset4, Config.MaxPackageSize ?? 512 * 1024), _lifetimeCts.Token);
                    break;
                case InvokeRequestType:
                    var offset5 = 0;
                    if (string.IsNullOrWhiteSpace(message.ReplyTo) || string.IsNullOrWhiteSpace(message.CorrelationId)) throw new InvalidOperationException("Invoke request is missing ReplyTo or CorrelationId.");
                    await HandleInvokeRequestAsync(BusInvokeRequestDtoSpanSerializer.ReadBusInvokeRequestDto(body, ref offset5, Config.MaxPackageSize ?? 512 * 1024), message.ReplyTo, message.CorrelationId, _lifetimeCts.Token);
                    break;
                case InvokeRequestCancelledType:
                    var offset6 = 0;
                    await HandleInvokeRequestCancelled(BusInvokeRequestCancelledDtoSpanSerializer.ReadBusInvokeRequestCancelledDto(body, ref offset6, Config.MaxPackageSize ?? 512 * 1024), _lifetimeCts.Token);
                    break;
            }
            await completion(message);
        }
        catch { await abandon(message); }
    }
    private async Task ProcessStreamingMessageAsync(ProcessMessageEventArgs args)
    {
        try
        {
            var body = args.Message.Body.ToArray();
            if (args.Message.ApplicationProperties.TryGetValue(MessageTypeKey, out var typeObj) && typeObj is string messageType)
            {
                switch (messageType)
                {
                    case StreamingRequestType:
                        var offset1 = 0;
                        var request = BusStreamingRequestDtoSpanSerializer.ReadBusStreamingRequestDto(body, ref offset1, Config.MaxPackageSize ?? 512 * 1024);
                        var key = new RequestArgumentIndexDto(request.Routing.RequestId, request.ArgumentIndex);
                        BusStreamingResponseDto response;
                        Func<Task>? onDone = null;
                        if (StreamingRequestHandlers.TryGetValue(key, out var registration))
                        {
                            var res = await registration.Invoke(request.StreamId, request.Cancelled, _lifetimeCts.Token);
                            response = res.Response;
                            onDone = res.Action;
                        }
                        else
                        {
                            response = new BusStreamingResponseDto(
                                request.Routing,
                                request.ArgumentIndex,
                                request.StreamId,
                                IsCompleted: true,
                                IsCancelled: request.Cancelled,
                                Exception: request.Cancelled ? null : new ExceptionDto("Streaming registration no longer exists.", null, Environment.StackTrace),
                                BinaryData: PooledBuffer.Empty);
                        }
                        try
                        {
                            if (!string.IsNullOrWhiteSpace(args.Message.ReplyTo))
                            {
                                var respData = CreateStreamingResponseData(response);
                                var respMessage = new ServiceBusMessage(respData);
                                respMessage.ApplicationProperties[MessageTypeKey] = StreamingResponseType;
                                await using var sender = _client!.CreateSender(args.Message.ReplyTo);
                                await sender.SendMessageAsync(respMessage, _lifetimeCts.Token);

                                if (onDone != null)
                                {
                                    _ = Task.Run(async () =>
                                    {
                                        try
                                        {
                                            await onDone.Invoke();
                                        }
                                        catch (Exception ex)
                                        {
                                            Logger.LogError(ex, "Received_StreamingRequest_FromServerAsync");
                                        }
                                    });
                                }
                            }
                            if (response.IsCompleted || response.IsCancelled || response.Exception != null)
                            {
                                await UnRegisterAsyncEnumerableArgument(request.Routing, request.ArgumentIndex);
                            }
                        }
                        finally
                        {
                            response.Dispose();
                        }
                        break;
                    case StreamingResponseType:
                        var offset2 = 0;
                        var streamingResp = BusStreamingResponseDtoSpanSerializer.ReadBusStreamingResponseDto(body, ref offset2, Config.MaxPackageSize ?? 512 * 1024);
                        var respKey = new RequestArgumentIndexStreamDto(streamingResp.Routing.RequestId, streamingResp.ArgumentIndex, streamingResp.StreamId);
                        if (StreamingResponseHandlers.TryGetValue(respKey, out var handler)) handler(streamingResp);
                        else streamingResp.Dispose();
                        break;
                }
            }
            await args.CompleteMessageAsync(args.Message);
        }
        catch { await args.AbandonMessageAsync(args.Message); }
    }
    private async Task HandleSendRequestAsync(BusSendRequestDto request, string replyTo, string correlationId, CancellationToken ct)
    {
        using var timeoutCts = new CancellationTokenSourceDispose(request.Routing.Timeout, ct);
        _activeRequests[request.Routing.RequestId] = timeoutCts;
        timeoutCts.CancelAfter(request.Routing.Timeout);
        try
        {
            BusSendRequestDoneDto ack;
            try
            {
                var responseRouting = request.Routing with { FromBusConnectionId = BusConnectionId, To = BusToChoice.ToBusConnection, ToBusConnectionId = request.Routing.FromBusConnectionId };
                await Send_SendRequest_ToServiceAsync(request, timeoutCts);
                ack = new BusSendRequestDoneDto(responseRouting, false, null);
            }
            catch (Exception ex)
            {
                ack = new BusSendRequestDoneDto(
                    request.Routing with
                    {
                        FromBusConnectionId = BusConnectionId,
                        To = BusToChoice.ToBusConnection,
                        ToBusConnectionId = request.Routing.FromBusConnectionId
                    },
                    false,
                    new ExceptionDto(ex));
            }
            var ackData = CreateSendRequestAckData(ack);
            var message = new ServiceBusMessage(ackData) { CorrelationId = correlationId };
            message.ApplicationProperties[MessageTypeKey] = SendRequestAckType;
            await using var sender = _client!.CreateSender(replyTo);
            await sender.SendMessageAsync(message, timeoutCts.Token);
        }
        finally { _activeRequests.TryRemove(request.Routing.RequestId, out _); }
    }
    private async Task HandleInvokeRequestAsync(BusInvokeRequestDto request, string replyTo, string correlationId, CancellationToken ct)
    {
        var timeoutCts = new CancellationTokenSourceDispose(request.Routing.Timeout, ct);
        _activeRequests[request.Routing.RequestId] = timeoutCts;
        timeoutCts.CancelAfter(request.Routing.Timeout);
        timeoutCts.Token.Register(() => _ = Task.Run(async () =>
        {
            await UnRegisterAsyncEnumerableArgument(request.Routing, -1);
            _activeRequests.TryRemove(request.Routing.RequestId, out _);
            timeoutCts.Dispose();
        }));
        try
        {
            BusInvokeRequestAckDto ack;
            try
            {
                var responseRouting = request.Routing with { FromBusConnectionId = BusConnectionId, To = BusToChoice.ToBusConnection, ToBusConnectionId = request.Routing.FromBusConnectionId };
                var enumerable = Send_InvokeRequest_ToServiceAsync(request, timeoutCts, timeoutCts.Token);
                RegisterAsyncEnumerableArgument<PooledBuffer>(request.Routing, -1, enumerable, static item => item, timeoutCts);
                ack = new BusInvokeRequestAckDto(responseRouting, true, false, null);
                var ackData = CreateInvokeRequestAckData(ack);
                var message = new ServiceBusMessage(ackData) { CorrelationId = correlationId };
                message.ApplicationProperties[MessageTypeKey] = InvokeRequestAckType;
                await using var sender = _client!.CreateSender(replyTo);
                await sender.SendMessageAsync(message, timeoutCts.Token);
            }
            catch (Exception ex)
            {
                var done = new BusInvokeRequestDoneDto(
                    request.Routing with
                    {
                        FromBusConnectionId = BusConnectionId,
                        To = BusToChoice.ToBusConnection,
                        ToBusConnectionId = request.Routing.FromBusConnectionId
                    },
                    false,
                    new ExceptionDto(ex));
                var doneData = CreateInvokeRequestDoneData(done);
                var message = new ServiceBusMessage(doneData) { CorrelationId = correlationId };
                message.ApplicationProperties[MessageTypeKey] = InvokeRequestDoneType;
                await using var sender = _client!.CreateSender(replyTo);
                await sender.SendMessageAsync(message, timeoutCts.Token);
                await timeoutCts.CancelAsync();
            }
        }
        catch (OperationCanceledException) { }
    }
    private async Task HandleSendAndForgetRequest(BusSendRequestDto request, CancellationToken ct)
    {
        using var timeoutCts = new CancellationTokenSourceDispose(request.Routing.Timeout, ct);
        _activeRequests[request.Routing.RequestId] = timeoutCts;
        timeoutCts.CancelAfter(request.Routing.Timeout);
        try { await Send_FireAndForgetRequest_ToServiceAsync(request, timeoutCts.Token); }
        finally { _activeRequests.TryRemove(request.Routing.RequestId, out _); }
    }
    private async Task HandleSendAndForgetRequestCancelled(BusSendRequestCancelledDto request, CancellationToken token)
    {
        if (_activeRequests.TryGetValue(request.Routing.RequestId, out var cts)) await cts.CancelAsync();
    }
    private async Task HandleSendRequestCancelled(BusSendRequestCancelledDto request, CancellationToken token)
    {
        if (_activeRequests.TryGetValue(request.Routing.RequestId, out var cts)) await cts.CancelAsync();
    }
    private async Task HandleInvokeRequestCancelled(BusInvokeRequestCancelledDto request, CancellationToken token)
    {
        if (_activeRequests.TryGetValue(request.Routing.RequestId, out var cts)) await cts.CancelAsync();
    }

    private async Task EnsureTopicExistsAsync(string topicName, CancellationToken ct)
    {
        if (await _adminClient!.TopicExistsAsync(topicName, ct)) return;
        try { await _adminClient.CreateTopicAsync(topicName, ct); }
        catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityAlreadyExists) { }
    }
    private async Task EnsureQueueExistsAsync(string queue, CancellationToken ct)
    {
        if (await _adminClient!.QueueExistsAsync(queue, ct)) return;
        try { await _adminClient.CreateQueueAsync(new CreateQueueOptions(queue) { AutoDeleteOnIdle = TimeSpan.FromMinutes(5) }, ct); }
        catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityAlreadyExists) { }
    }
    private Task ProcessErrorAsync(ProcessErrorEventArgs args)
    {
        Logger.LogError(args.Exception, "Azure Service Bus error in context {Context}", args.ErrorSource);
        return Task.CompletedTask;
    }

    public void RegisterTimeout(BusRoutingDto routing, CancellationTokenSourceDispose cts)
    {
        _activeRequests[routing.RequestId] = cts;
    }
    public void UnRegisterTimeout(BusRoutingDto routing, CancellationTokenSourceDispose cts)
    {
        _activeRequests.TryRemove(routing.RequestId, out _);
    }

    protected IAsyncEnumerable<T> RegisterRemoteAsyncEnumerableArgument<T>(BusRoutingDto routing, int argumentIndex, Func<PooledBuffer, T> deserializer, CancellationTokenSourceDispose timeoutCts)
    {
        return new RemoteAsyncEnumerable<T>(
            timeoutCts: timeoutCts,
            construct: (StreamId streamId, IRemoteAsyncEnumerator<T> enumerator, CancellationToken ct) =>
            {
                var key = new RequestArgumentIndexStreamDto(routing.RequestId, argumentIndex, streamId);
                StreamingResponseHandlers.TryAdd(key, message =>
                {
                    using (message)
                    {
                        // FIX 1: Als de zender actief heeft gecanceld, geef de TaskCanceledException direct door
                        if (message.IsCancelled)
                        {
                            enumerator.Complete(new TaskCanceledException(message.Exception?.Message ?? "De stream is gecanceld door de zender."));
                            return;
                        }

                        // FIX 2: Als de zender halverwege is gecrasht (ExceptionMessage ingevuld),
                        // breek dan de lokale foreach af met een keiharde RemoteException!
                        if (message.Exception != null)
                        {
                            enumerator.Complete(new RemoteException(message.Exception));
                            return;
                        }

                        // Als de zender netjes klaar is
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
                            enumerator.Complete(ex);
                        }
                    }
                });
            },

            requestNext: (StreamId streamId, IRemoteAsyncEnumerator<T> enumerator, CancellationToken ct) =>
            {
                return SendStreamingRequestAsync(
                    routing,
                    argumentIndex,
                    streamId,
                    false,
                    ct);
            },

            cancelled: (StreamId streamId, IRemoteAsyncEnumerator<T> enumerator) =>
            {
                return SendStreamingRequestAsync(
                    routing,
                    argumentIndex,
                    streamId,
                    true,
                    default);
            },

            dispose: (StreamId streamId) =>
            {
                var key = new RequestArgumentIndexStreamDto(routing.RequestId, argumentIndex, streamId);
                StreamingResponseHandlers.TryRemove(key, out _);
            });
    }
    public void RegisterAsyncEnumerableArgument<T>(BusRoutingDto routing, int argumentIndex, IAsyncEnumerable<T> source, Func<T, PooledBuffer> serializer, CancellationTokenSourceDispose timeoutCts)
    {
        StreamingRequestHandlers.TryAdd(new RequestArgumentIndexDto(routing.RequestId, argumentIndex), new BusAsyncEnumerableRegistration<T>(async (activeStreams, streamId, cancelled, ct) =>
        {
            var (enumerator, gate, linkedCts) = activeStreams.GetOrAdd(streamId, _ =>
            {
                var cts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token);
                return new BusAsyncEnumerableRegistrationInstance<T>(
                    source.GetAsyncEnumerator(cts.Token),
                    new SemaphoreSlim(1, 1), cts);
            });
            async Task Cleanup()
            {
                activeStreams.TryRemove(streamId, out _);
                await enumerator.DisposeAsync();
            }
            var entered = false;
            try
            {
                await gate.WaitAsync(ct); entered = true;
                bool hasNext;
                T currentItem = default!;
                Exception? ex = null;

                try
                {
                    hasNext = !cancelled && await enumerator.MoveNextAsync();
                    if (hasNext) currentItem = enumerator.Current;
                }
                catch (Exception ex2)
                {
                    hasNext = false;
                    ex = ex2;
                }
                var isCompleted = !hasNext || cancelled || ex != null;
                var response = new BusStreamingResponseDto(
                    routing,
                    argumentIndex,
                    streamId,
                    isCompleted,
                    cancelled,
                    ex == null ? null : new ExceptionDto(ex),
                    hasNext ? serializer(currentItem) : PooledBuffer.Empty);
                if (isCompleted)
                    await Cleanup();
                return new BusAsyncEnumerableRegistrationResponse(response, null);
            }
            catch (OperationCanceledException ex)
            {
                await Cleanup();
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
                await Cleanup();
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
            finally { if (entered) gate.Release(); }
        }));
    }
    public async Task UnRegisterAsyncEnumerableArgument(BusRoutingDto routing, int argumentIndex)
    {
        if (StreamingRequestHandlers.TryRemove(new RequestArgumentIndexDto(routing.RequestId, argumentIndex), out var registration)) await registration.DisposeAsync();
    }

    private byte[] CreateSendRequestData(BusSendRequestDto sendrequest)
    {
        var offset = 0;
        var length = BusSendRequestDtoSpanSerializer.Length(ref offset, sendrequest);
        var payload = new byte[length];
        var span = new Span<byte>(payload);
        offset = 0;
        BusSendRequestDtoSpanSerializer.Write(ref span, ref offset, sendrequest);
        return payload;
    }
    private byte[] CreateSendRequestCancelledData(BusSendRequestCancelledDto sendrequestcancelled)
    {
        var offset = 0;
        var length = BusSendRequestCancelledDtoSpanSerializer.Length(ref offset, sendrequestcancelled);
        var payload = new byte[length];
        var span = new Span<byte>(payload);
        offset = 0;
        BusSendRequestCancelledDtoSpanSerializer.Write(ref span, ref offset, sendrequestcancelled);
        return payload;
    }
    private byte[] CreateSendRequestAckData(BusSendRequestDoneDto ack)
    {
        var offset = 0;
        var length = BusSendRequestDoneDtoSpanSerializer.Length(ref offset, ack);
        var ackData = new byte[length];
        offset = 0;
        var span = new Span<byte>(ackData);
        BusSendRequestDoneDtoSpanSerializer.Write(ref span, ref offset, ack);
        return ackData;
    }
    private byte[] CreateInvokeRequestData(BusInvokeRequestDto invokerequest)
    {
        var offset = 0;
        var length = BusInvokeRequestDtoSpanSerializer.Length(ref offset, invokerequest);
        var payload = new byte[length];
        offset = 0;
        var span = new Span<byte>(payload);
        BusInvokeRequestDtoSpanSerializer.Write(ref span, ref offset, invokerequest);
        return payload;
    }
    private byte[] CreateInvokeRequestCancelledData(BusInvokeRequestCancelledDto invokerequestcancelled)
    {
        var offset = 0;
        var length = BusInvokeRequestCancelledDtoSpanSerializer.Length(ref offset, invokerequestcancelled);
        var payload = new byte[length];
        offset = 0;
        var span = new Span<byte>(payload);
        BusInvokeRequestCancelledDtoSpanSerializer.Write(ref span, ref offset, invokerequestcancelled);
        return payload;
    }
    private byte[] CreateInvokeRequestAckData(BusInvokeRequestAckDto ack)
    {
        var offset = 0;
        var length = BusInvokeRequestAckDtoSpanSerializer.Length(ref offset, ack);
        var data = new byte[length];
        offset = 0;
        var span = new Span<byte>(data);
        BusInvokeRequestAckDtoSpanSerializer.Write(ref span, ref offset, ack);
        return data;
    }
    private byte[] CreateInvokeRequestDoneData(BusInvokeRequestDoneDto ack)
    {
        var offset = 0;
        var length = BusInvokeRequestDoneDtoSpanSerializer.Length(ref offset, ack);
        var data = new byte[length];
        offset = 0;
        var span = new Span<byte>(data);
        BusInvokeRequestDoneDtoSpanSerializer.Write(ref span, ref offset, ack);
        return data;
    }
    private byte[] CreateStreamingRequestData(BusStreamingRequestDto request)
    {
        var offset = 0;
        var length = BusStreamingRequestDtoSpanSerializer.Length(ref offset, request);
        var data = new byte[length];
        offset = 0;
        var span = new Span<byte>(data);
        BusStreamingRequestDtoSpanSerializer.Write(ref span, ref offset, request);
        return data;
    }
    private byte[] CreateStreamingResponseData(BusStreamingResponseDto response)
    {
        var offset = 0;
        var length = BusStreamingResponseDtoSpanSerializer.Length(ref offset, response);
        var data = new byte[length];
        offset = 0;
        var span = new Span<byte>(data);
        BusStreamingResponseDtoSpanSerializer.Write(ref span, ref offset, response);
        return data;
    }

    public async ValueTask DisposeAsync()
    {
        _lifetimeCts.Cancel();
        if (StartTask != null) await StartTask;
        await SubscriptionLock.WaitAsync();
        try
        {
            foreach (var reg in ServiceConsumers.Values) foreach (var proc in reg.Processors) await proc.CloseAsync(CancellationToken.None);
            ServiceConsumers.Clear();
        }
        finally { SubscriptionLock.Release(); }
        foreach (var reg in StreamingRequestHandlers.Values) await reg.DisposeAsync();
        StreamingRequestHandlers.Clear(); StreamingResponseHandlers.Clear();
        if (_streamingRequestProcessor != null) await _streamingRequestProcessor.DisposeAsync();
        if (_streamingResponseProcessor != null) await _streamingResponseProcessor.DisposeAsync();
        if (_adminClient != null && Initialized)
        {
            await _adminClient.DeleteQueueAsync(StreamingRequestQueue);
            await _adminClient.DeleteQueueAsync(StreamingResponseQueue);
        }
        foreach (var sender in ServiceSenders.Values) if (sender.IsValueCreated) await sender.Value.DisposeAsync();
        ServiceSenders.Clear();
        if (_client != null) await _client.DisposeAsync();
        _lifetimeCts.Dispose(); SubscriptionLock.Dispose(); System.GC.SuppressFinalize(this);
    }
    private interface IProcessorHandle { Task CloseAsync(CancellationToken ct); }
    private class StandardProcessorHandle(ServiceBusProcessor p) : IProcessorHandle
    {
        public Task CloseAsync(CancellationToken ct) => p.CloseAsync(ct);
    }
    private class ServiceConsumerProcessorRegistration
    {
        public HashSet<ServiceSubscriptionId> Subscriptions { get; } = [];
        public List<IProcessorHandle> Processors { get; } = [];
    }
}