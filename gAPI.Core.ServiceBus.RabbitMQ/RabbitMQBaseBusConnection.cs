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
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace gAPI.Core.ServiceBus.RabbitMQ;

public abstract class RabbitMQBaseBusConnection(
#pragma warning disable CS9113 // Parameter is unread.
    IHostApplicationLifetime appLifetime,
#pragma warning restore CS9113 // Parameter is unread.
    ILoggerFactory loggerFactory,
    ServiceBusConfig config)
    : IBaseBusConnection, IAsyncDisposable
{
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
    private const string StreamingRequestType = "streaming-request";
    private const string StreamingResponseType = "streaming-response";

    public ServiceBusConfig Config { get; } = config;
    private readonly ILogger<RabbitMQBaseBusConnection> Logger = loggerFactory.CreateLogger<RabbitMQBaseBusConnection>();

    private readonly ConcurrentDictionary<RequestArgumentIndexStreamDto, Action<BusStreamingResponseDto>> StreamingResponseHandlers = [];
    private readonly ConcurrentDictionary<RequestArgumentIndexDto, IBusAsyncEnumerableRegistration> StreamingRequestHandlers = [];
    private readonly ConcurrentDictionary<ServiceId, ServiceConsumerRegistration> ServiceConsumers = new();
    private readonly ConcurrentDictionary<RequestId, CancellationTokenSourceDispose> _activeRequests = new();


    private readonly SemaphoreSlim SubscriptionLock = new(1, 1);
    private readonly SemaphoreSlim PublishLock = new(1, 1);
    private readonly SemaphoreSlim ConnectionLock = new(1, 1);
    private readonly CancellationTokenSource _lifetimeCts = new();

    private IConnection? _connection;
    private IChannel? _channel;
    private IChannel? _publishChannel;
    private IChannel? _persistentPublishChannel;
    private IChannel? _streamingConsumerChannel;
    private IChannel? _streamingResponseConsumerChannel;

    private string? _streamingQueueName;
    private string? _streamingConsumerTag;
    private string? _streamingResponseQueueName;
    private string? _streamingResponseConsumerTag;

    public bool Initialized { get; private set; }
    public BusConnectionId BusConnectionId { get; private set; } = BusConnectionId.New();

    private readonly object StartLock = new();
    private Task? StartTask;

    public void Start(CancellationToken ct)
    {
        lock (StartLock)
            StartTask ??= StartConnectionAsync(ct);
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
            try
            {
                await TryConnectAsync(ct);
                if (_connection?.IsOpen == true && Initialized)
                    return;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Logger.LogWarning(ex, "RabbitMQ connection unavailable; retrying.");
            }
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

            var factory = new ConnectionFactory { Uri = new Uri(Config.ConnectionString) };
            _connection = await factory.CreateConnectionAsync(ct);
            _connection.ConnectionShutdownAsync += async (_, _) =>
            {
                if (!_lifetimeCts.IsCancellationRequested)
                    await OnDisconnectedAsync(_lifetimeCts.Token);
            };
            _connection.RecoverySucceededAsync += async (_, _) =>
            {
                if (!_lifetimeCts.IsCancellationRequested)
                    await OnRestoreSubscriptionsAsync(_lifetimeCts.Token);
            };
            _channel = await _connection.CreateChannelAsync(cancellationToken: ct);
            _publishChannel = await _connection.CreateChannelAsync(cancellationToken: ct);

            var result = await _channel.QueueDeclareAsync(
                queue: $"q.AutoBus.streaming.{BusConnectionId}",
                durable: false, exclusive: true, autoDelete: true, cancellationToken: ct);

            _streamingQueueName = result.QueueName;
            var responseQueue = await _channel.QueueDeclareAsync(
                queue: $"q.AutoBus.streaming.responses.{BusConnectionId}",
                durable: false, exclusive: true, autoDelete: true, cancellationToken: ct);
            _streamingResponseQueueName = responseQueue.QueueName;
            await StartStreamingResponseConsumerAsync(ct);
            await StartStreamingConsumerAsync(ct);
            Initialized = true;
        }
        finally
        {
            ConnectionLock.Release();
        }
    }

    public async Task SendFireAndForgetAsync(BusRoutingDto routing, PooledBuffer data, CancellationToken ct)
    {
        if (routing.deliveryMode == DeliveryMode.Persistent) throw new InvalidOperationException("Persistent delivery requires Task.");
        await WaitForConnectionAsync(ct);

        var sendrequest = new BusSendRequestDto(routing, data);
        var payload = CreateSendRequestData(sendrequest);

        var properties = new BasicProperties
        {
            Type = SendAndForgetRequestType,
            DeliveryMode =
                routing.deliveryMode == DeliveryMode.Transient
                ? DeliveryModes.Transient
                : DeliveryModes.Persistent
        };

        var exchange = routing.To ==
            BusToChoice.ToAll
            ? $"ex.{routing.ServiceId}.fanout"
            : $"ex.{routing.ServiceId}.direct";

        var routingKey = routing.To switch
        {
            BusToChoice.ToAll => "",
            BusToChoice.ToBusConnection => $"connection.{routing.ToBusConnectionId}",
            BusToChoice.ToServiceSubscription => $"subscription.{routing.ToServiceSubscriptionId}",
            _ => routing.ServiceId.ToString()
        };
        await PublishRawAsync(exchange, routingKey, payload, ct, null, properties);

        //ct.Register(async () =>
        //{
        //    try
        //    {
        //        var sendrequestcancelled = new BusSendRequestCancelledDto(routing, "Unknown");
        //        var payload = CreateSendRequestCancelledData(sendrequestcancelled);
        //        var properties = new BasicProperties
        //        {
        //            Type = SendAndForgetRequestCancelledType,
        //            DeliveryMode =
        //                routing.deliveryMode == DeliveryMode.Transient
        //                ? DeliveryModes.Transient
        //                : DeliveryModes.Persistent
        //        };
        //        await PublishRawAsync(exchange, routingKey, payload, ct, null, properties);
        //    }
        //    catch (Exception ex)
        //    {
        //        Logger.LogError(ex, "Failed to send cancellation message");
        //    }
        //});
    }
    private async Task PublishPersistentAsync(BusRoutingDto routing, PooledBuffer data, CancellationToken ct)
    {
        if (routing.To != BusToChoice.ToAny)
            throw new InvalidOperationException("Persistent delivery requires ToAny.");
        await WaitForConnectionAsync(ct);
        var payload = CreateSendRequestData(new BusSendRequestDto(routing, data));
        await PublishLock.WaitAsync(ct);
        try
        {
            if (_persistentPublishChannel?.IsOpen != true)
                _persistentPublishChannel = await _connection!.CreateChannelAsync(new CreateChannelOptions(true, true), ct);
            var queue = $"q.{routing.ServiceId}.any";
            await _persistentPublishChannel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);
            var properties = new BasicProperties { Type = PersistentSendRequestType, DeliveryMode = DeliveryModes.Persistent, MessageId = routing.RequestId.Value };
            await _persistentPublishChannel.BasicPublishAsync("", queue, true, properties, payload, ct);
        }
        finally { PublishLock.Release(); }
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
        var replyConsumerChannel = await _connection!.CreateChannelAsync(cancellationToken: ct);

        try
        {
            var replyQueue = await replyConsumerChannel.QueueDeclareAsync(
                queue: "", durable: false, exclusive: true, autoDelete: true, cancellationToken: ct);

            var ackCompletion = new TaskCompletionSource<BusSendRequestDoneDto>(TaskCreationOptions.RunContinuationsAsynchronously);

            var consumer = new AsyncEventingBasicConsumer(replyConsumerChannel);
            consumer.ReceivedAsync += (_, ea) =>
            {
                if (ea.BasicProperties.CorrelationId != correlationId || ea.BasicProperties.Type != SendRequestAckType)
                    return Task.CompletedTask;

                try
                {
                    var offset = 0;
                    var ack = BusSendRequestDoneDtoSpanSerializer.ReadBusSendRequestDoneDto(ea.Body.Span, ref offset, Config.MaxPackageSize ?? 512 * 1024);
                    ackCompletion.TrySetResult(ack);
                }
                catch (Exception ex)
                {
                    ackCompletion.TrySetException(ex);
                }
                return Task.CompletedTask;
            };

            await replyConsumerChannel.BasicConsumeAsync(replyQueue.QueueName, autoAck: true, consumer: consumer, cancellationToken: ct);

            await PublishAsync(routing, data, isInvoke: false, ct, replyTo: replyQueue.QueueName, correlationId: correlationId);

            timeoutCts.CancelAfter(routing.Timeout);
            var message = await ackCompletion.Task.WaitAsync(routing.Timeout, ct);

            if (message.Exception != null)
                throw new RemoteException(message.Exception);
        }
        finally
        {
            await replyConsumerChannel.CloseAsync();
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
        var replyConsumerChannel = await _connection!.CreateChannelAsync(cancellationToken: ct);

        try
        {
            var replyQueue = await replyConsumerChannel.QueueDeclareAsync(
                queue: "", durable: false, exclusive: true, autoDelete: true, cancellationToken: ct);

            var ackCompletion = new TaskCompletionSource<BusInvokeRequestAckDto>(TaskCreationOptions.RunContinuationsAsynchronously);

            var consumer = new AsyncEventingBasicConsumer(replyConsumerChannel);
            consumer.ReceivedAsync += (_, ea) =>
            {
                timeoutCts.CancelAfter(routing.Timeout);

                if (ea.BasicProperties.CorrelationId != correlationId)
                    return Task.CompletedTask;

                if (ea.BasicProperties.Type == InvokeRequestAckType)
                {
                    try
                    {
                        var offset = 0;
                        var ack = BusInvokeRequestAckDtoSpanSerializer.ReadBusInvokeRequestAckDto(ea.Body.Span, ref offset, Config.MaxPackageSize ?? 512 * 1024);
                        if (ack != null) ackCompletion.TrySetResult(ack);
                    }
                    catch (Exception ex)
                    {
                        ackCompletion.TrySetException(ex);
                    }
                }
                if (ea.BasicProperties.Type == InvokeRequestDoneType)
                {
                    try
                    {
                        var offset = 0;
                        var message = BusInvokeRequestDoneDtoSpanSerializer.ReadBusInvokeRequestDoneDto(ea.Body.Span, ref offset, Config.MaxPackageSize ?? 512 * 1024);
                        if (message != null)
                        {
                            if (message.Cancelled)
                                ackCompletion.SetCanceled(ct);
                            else if (message.Exception != null)
                                ackCompletion.SetException(new RemoteException(message.Exception));
                            else
                                ackCompletion.SetCanceled(ct);
                        }
                    }
                    catch (Exception ex)
                    {
                        ackCompletion.TrySetException(ex);
                    }
                }
                return Task.CompletedTask;
            };

            await replyConsumerChannel.BasicConsumeAsync(replyQueue.QueueName, autoAck: true, consumer: consumer, cancellationToken: ct);

            // STAP 1 & 2: => Invoke sturen & wachten op de InvokeAck / InvokeDone
            await PublishAsync(routing, data, isInvoke: true, ct, replyTo: replyQueue.QueueName, correlationId: correlationId);

            timeoutCts.CancelAfter(routing.Timeout);
            var ackResult = await ackCompletion.Task.WaitAsync(routing.Timeout, ct);

            var streamId = StreamId.New();
            var argumentIndex = -1; // -1 representeert de return-stream van de methode
            var responseKey = new RequestArgumentIndexStreamDto(ackResult.Routing.RequestId, argumentIndex, streamId);

            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var responseCompletion = new TaskCompletionSource<BusStreamingResponseDto>(TaskCreationOptions.RunContinuationsAsynchronously);

                    StreamingResponseHandlers[responseKey] = response => responseCompletion.TrySetResult(response);

                    // STAP 3 & 5: => Vraag om volgend item / "Is er nog meer?" via StreamingRequest
                    await SendStreamingRequestAsync(ackResult.Routing, argumentIndex, streamId, cancelled: false, ct);

                    // STAP 4 & 6: <= Wacht op de StreamingResponse van de service
                    timeoutCts.CancelAfter(routing.Timeout);
                    var message = await responseCompletion.Task.WaitAsync(routing.Timeout, ct);

                    if (message.Exception != null)
                        throw new RemoteException(message.Exception);

                    // STAP 6b: De service stuurt Done terug, we sluiten de lus
                    if (message.IsCompleted)
                    {
                        break;
                    }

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
            await replyConsumerChannel.CloseAsync();
        }
    }

    private Task SendStreamingRequestAsync(BusRoutingDto routing, int argumentIndex, StreamId streamId, bool cancelled, CancellationToken ct)
    {
        if (!Initialized || _channel == null || _publishChannel == null || _connection == null)
            throw new InvalidOperationException("Bus connection is not initialized. Call TryConnectAsync first.");

        var request = new BusStreamingRequestDto(routing, argumentIndex, streamId, cancelled);
        var properties = new BasicProperties { Type = StreamingRequestType, ReplyTo = _streamingResponseQueueName };
        byte[] data = CreateStreamingRequestData(request);

        return PublishRawAsync("", $"q.AutoBus.streaming.{routing.FromBusConnectionId}", data, ct, properties: properties);
    }
    private async Task PublishAsync(BusRoutingDto routing, PooledBuffer data, bool isInvoke, CancellationToken ct, string? replyTo = null, string? correlationId = null)
    {
        if (!Initialized || _channel == null || _publishChannel == null || _connection == null)
            throw new InvalidOperationException("Bus connection is not initialized. Call TryConnectAsync first.");

        byte[] payload;
        if (isInvoke)
        {
            var invokerequest = new BusInvokeRequestDto(routing, data);
            payload = CreateInvokeRequestData(invokerequest);
        }
        else
        {
            var sendrequest = new BusSendRequestDto(routing, data);
            payload = CreateSendRequestData(sendrequest);
        }

        var properties = new BasicProperties
        {
            Type =
                isInvoke
                ? InvokeRequestType
                : SendRequestType,
            DeliveryMode =
                routing.deliveryMode == DeliveryMode.Transient
                ? DeliveryModes.Transient
                : DeliveryModes.Persistent,
            ReplyTo = replyTo,
            CorrelationId = correlationId
        };

        var exchange = routing.To ==
            BusToChoice.ToAll
            ? $"ex.{routing.ServiceId}.fanout"
            : $"ex.{routing.ServiceId}.direct";

        var routingKey = routing.To switch
        {
            BusToChoice.ToAll => "",
            BusToChoice.ToBusConnection => $"connection.{routing.ToBusConnectionId}",
            BusToChoice.ToServiceSubscription => $"subscription.{routing.ToServiceSubscriptionId}",
            _ => routing.ServiceId.ToString()
        };
        await PublishRawAsync(exchange, routingKey, payload, ct, correlationId, properties);
        ct.Register(async () =>
        {
            try
            {
                byte[] payload;
                if (isInvoke)
                {
                    var invokerequest = new BusInvokeRequestCancelledDto(routing, "Unknown");
                    payload = CreateInvokeRequestCancelledData(invokerequest);
                }
                else
                {
                    var sendrequest = new BusSendRequestCancelledDto(routing, "Unknown");
                    payload = CreateSendRequestCancelledData(sendrequest);
                }
                var properties = new BasicProperties
                {
                    Type =
                        isInvoke
                        ? InvokeRequestCancelledType
                        : SendRequestCancelledType,
                    DeliveryMode =
                        routing.deliveryMode == DeliveryMode.Transient
                        ? DeliveryModes.Transient
                        : DeliveryModes.Persistent,
                    ReplyTo = replyTo,
                    CorrelationId = correlationId
                };
                await PublishRawAsync(exchange, routingKey, payload, CancellationToken.None, null, properties);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Failed to send cancellation message");

            }
        });
    }
    private async Task PublishRawAsync(string exchange, string routingKey, byte[] payload, CancellationToken ct, string? correlationId = null, BasicProperties? properties = null)
    {
        await PublishLock.WaitAsync(ct);
        try
        {
            properties ??= new BasicProperties { CorrelationId = correlationId };
            await _publishChannel!.BasicPublishAsync(exchange, routingKey, false, properties, payload, ct);
        }
        finally
        {
            PublishLock.Release();
        }
    }

    // This is called AFTER the service has been registered for service routing
    // (with the Send_SendRequest_ToServiceAsync / Send_InvokeRequest_ToServiceAsync calls)
    protected async Task SendSubscribeAsync(object service, ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct)
    {
        await WaitForConnectionAsync(ct);
        await SubscriptionLock.WaitAsync(ct);
        try
        {
            var channel = _channel ?? throw new InvalidOperationException("RabbitMQ channel is not initialized.");
            var directExchange = $"ex.{serviceId}.direct";
            var fanoutExchange = $"ex.{serviceId}.fanout";
            var anyQueue = $"q.{serviceId}.any";
            var allQueue = $"q.{serviceId}.all.{BusConnectionId}";
            var targetedQueue = $"q.{serviceId}.connection.{BusConnectionId}";
            if (!ServiceConsumers.TryGetValue(serviceId, out var registration))
            {
                registration = new ServiceConsumerRegistration();
                await channel.ExchangeDeclareAsync(directExchange, ExchangeType.Direct, durable: true, cancellationToken: ct);
                await channel.ExchangeDeclareAsync(fanoutExchange, ExchangeType.Fanout, durable: true, cancellationToken: ct);
                await channel.QueueDeclareAsync(anyQueue, durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);
                await channel.QueueBindAsync(anyQueue, directExchange, serviceId.ToString(), cancellationToken: ct);
                await channel.QueueDeclareAsync(allQueue, durable: false, exclusive: true, autoDelete: true, cancellationToken: ct);
                await channel.QueueBindAsync(allQueue, fanoutExchange, "", cancellationToken: ct);
                await channel.QueueDeclareAsync(targetedQueue, durable: false, exclusive: true, autoDelete: true, cancellationToken: ct);
                await channel.QueueBindAsync(targetedQueue, directExchange, $"connection.{BusConnectionId}", cancellationToken: ct);
                try
                {
                    await channel.QueueBindAsync(targetedQueue, directExchange, $"subscription.{subscriptionId}", cancellationToken: ct);
                    registration.Consumers.Add(await StartConsumerAsync(anyQueue, ct));
                    registration.Consumers.Add(await StartConsumerAsync(allQueue, ct));
                    registration.Consumers.Add(await StartConsumerAsync(targetedQueue, ct));
                    registration.Subscriptions.Add(subscriptionId);
                    ServiceConsumers.TryAdd(serviceId, registration);
                }
                catch
                {
                    await StopConsumersAsync(registration, CancellationToken.None);
                    throw;
                }
            }
            else if (!registration.Subscriptions.Contains(subscriptionId))
            {
                await channel.QueueBindAsync(targetedQueue, directExchange, $"subscription.{subscriptionId}", cancellationToken: ct);
                registration.Subscriptions.Add(subscriptionId);
            }
            // RabbitMQ automatic recovery restores queues, bindings and consumers.
            // Replaying the same subscription ID only fires the lifecycle callback.
        }
        finally { SubscriptionLock.Release(); }

        if (service is IBusServiceSubscription subscription)
            await subscription.OnSubscribedAsync(serviceId, subscriptionId, ct);
    }

    protected async Task SendUnsubscribeAsync(object service, ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct)
    {
        await SubscriptionLock.WaitAsync(ct);
        try
        {
            if (!ServiceConsumers.TryGetValue(serviceId, out var registration) || !registration.Subscriptions.Contains(subscriptionId))
                return;
            if (_channel?.IsOpen == true)
                await _channel.QueueUnbindAsync($"q.{serviceId}.connection.{BusConnectionId}", $"ex.{serviceId}.direct", $"subscription.{subscriptionId}", cancellationToken: ct);
            registration.Subscriptions.Remove(subscriptionId);
            if (registration.Subscriptions.Count == 0)
            {
                ServiceConsumers.TryRemove(serviceId, out _);
                await StopConsumersAsync(registration, ct);
                if (_channel?.IsOpen == true)
                {
                    await _channel.QueueDeleteAsync($"q.{serviceId}.all.{BusConnectionId}", cancellationToken: ct);
                    await _channel.QueueDeleteAsync($"q.{serviceId}.connection.{BusConnectionId}", cancellationToken: ct);
                }
            }
        }
        finally { SubscriptionLock.Release(); }

        if (service is IBusServiceSubscription subscription)
            await subscription.OnUnsubscribedAsync(serviceId, subscriptionId, ct);
    }

    private async Task<ConsumerHandle> StartConsumerAsync(string queueName, CancellationToken ct)
    {
        var consumerChannel = await _connection!.CreateChannelAsync(cancellationToken: ct);
        try
        {
            var consumer = new AsyncEventingBasicConsumer(consumerChannel);
            consumer.ReceivedAsync += async (_, ea) =>
            {
                try
                {
                    var body = ea.Body.ToArray();
                    var messageType = ea.BasicProperties.Type;
                    switch (messageType)
                    {
                        case SendAndForgetRequestType:
                            var offset1 = 0;
                            var sendRequest1 = BusSendRequestDtoSpanSerializer.ReadBusSendRequestDto(body, ref offset1, Config.MaxPackageSize ?? 512 * 1024);
                            await HandleSendAndForgetRequest(sendRequest1, _lifetimeCts.Token);
                            break;
                        case SendAndForgetRequestCancelledType:
                            var offset2 = 0;
                            var sendRequestCancelled2 = BusSendRequestCancelledDtoSpanSerializer.ReadBusSendRequestCancelledDto(body, ref offset2, Config.MaxPackageSize ?? 512 * 1024);
                            await HandleSendAndForgetRequestCancelled(sendRequestCancelled2, _lifetimeCts.Token);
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
                            var sendRequest3 = BusSendRequestDtoSpanSerializer.ReadBusSendRequestDto(body, ref offset3, Config.MaxPackageSize ?? 512 * 1024);
                            var replyTo3 = ea.BasicProperties.ReplyTo;
                            var correlationId3 = ea.BasicProperties.CorrelationId;
                            if (string.IsNullOrWhiteSpace(replyTo3) || string.IsNullOrWhiteSpace(correlationId3))
                                throw new InvalidOperationException("Send request is missing ReplyTo or CorrelationId.");
                            await HandleSendRequestAsync(sendRequest3, replyTo3, correlationId3, _lifetimeCts.Token);
                            break;
                        case SendRequestCancelledType:
                            var offset4 = 0;
                            var sendRequestCancelled4 = BusSendRequestCancelledDtoSpanSerializer.ReadBusSendRequestCancelledDto(body, ref offset4, Config.MaxPackageSize ?? 512 * 1024);
                            await HandleSendRequestCancelled(sendRequestCancelled4, _lifetimeCts.Token);
                            break;
                        case InvokeRequestType:
                            var offset5 = 0;
                            var invRequest5 = BusInvokeRequestDtoSpanSerializer.ReadBusInvokeRequestDto(body, ref offset5, Config.MaxPackageSize ?? 512 * 1024);
                            var replyTo5 = ea.BasicProperties.ReplyTo;
                            var correlationId5 = ea.BasicProperties.CorrelationId;
                            if (string.IsNullOrWhiteSpace(replyTo5) || string.IsNullOrWhiteSpace(correlationId5))
                                throw new InvalidOperationException("Invoke request is missing ReplyTo or CorrelationId.");
                            await HandleInvokeRequestAsync(invRequest5, replyTo5, correlationId5, _lifetimeCts.Token);
                            break;
                        case InvokeRequestCancelledType:
                            var offset6 = 0;
                            var invokeRequestCancelled6 = BusInvokeRequestCancelledDtoSpanSerializer.ReadBusInvokeRequestCancelledDto(body, ref offset6, Config.MaxPackageSize ?? 512 * 1024);
                            await HandleInvokeRequestCancelled(invokeRequestCancelled6, _lifetimeCts.Token);
                            break;
                        default:
                            throw new InvalidOperationException($"Unknown bus message type: {messageType ?? "(null)"}");
                    }
                    await consumerChannel.BasicAckAsync(ea.DeliveryTag, multiple: false);
                }
                catch
                {
                    await consumerChannel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true);
                }
            };
            var consumerTag = await consumerChannel.BasicConsumeAsync(queueName, autoAck: false, consumer: consumer, cancellationToken: ct);
            return new ConsumerHandle(consumerChannel, consumerTag);
        }
        catch { await consumerChannel.CloseAsync(); throw; }
    }
    private async Task StopConsumersAsync(ServiceConsumerRegistration registration, CancellationToken ct)
    {
        foreach (var consumer in registration.Consumers)
        {
            try { await consumer.Channel.BasicCancelAsync(consumer.ConsumerTag, cancellationToken: ct); }
            finally { await consumer.Channel.CloseAsync(); }
        }
        registration.Consumers.Clear();
    }

    private async Task HandleSendAndForgetRequest(BusSendRequestDto request, CancellationToken ct)
    {
        using var timeoutCts = new CancellationTokenSourceDispose(request.Routing.Timeout, ct);
        _activeRequests[request.Routing.RequestId] = timeoutCts;
        timeoutCts.CancelAfter(request.Routing.Timeout);
        ct = timeoutCts.Token;

        try
        {
            await Send_FireAndForgetRequest_ToServiceAsync(request, timeoutCts.Token);
        }
        finally
        {
            _activeRequests.TryRemove(request.Routing.RequestId, out _);
        }
    }
    private async Task HandleSendAndForgetRequestCancelled(BusSendRequestCancelledDto request, CancellationToken token)
    {
        if (_activeRequests.TryGetValue(request.Routing.RequestId, out var cts) == false)
            return;

        await cts.CancelAsync();
    }
    private async Task HandleSendRequestAsync(BusSendRequestDto request, string replyTo, string correlationId, CancellationToken ct)
    {
        using var timeoutCts = new CancellationTokenSourceDispose(request.Routing.Timeout, ct);
        _activeRequests[request.Routing.RequestId] = timeoutCts;
        timeoutCts.CancelAfter(request.Routing.Timeout);
        ct = timeoutCts.Token;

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
            var properties = new BasicProperties { Type = SendRequestAckType, CorrelationId = correlationId };
            var ackData = CreateSendRequestAckData(ack);
            await PublishRawAsync("", replyTo, ackData, timeoutCts.Token, correlationId, properties);
        }
        finally
        {
            _activeRequests.TryRemove(request.Routing.RequestId, out _);
        }
    }
    private async Task HandleSendRequestCancelled(BusSendRequestCancelledDto request, CancellationToken token)
    {
        if (_activeRequests.TryGetValue(request.Routing.RequestId, out var cts) == false)
            return;

        await cts.CancelAsync();
    }
    private async Task HandleInvokeRequestAsync(BusInvokeRequestDto request, string replyTo, string correlationId, CancellationToken ct)
    {
        var timeoutCts = new CancellationTokenSourceDispose(request.Routing.Timeout, ct);
        _activeRequests[request.Routing.RequestId] = timeoutCts;
        timeoutCts.CancelAfter(request.Routing.Timeout);
        timeoutCts.Token.Register(() =>
        {
            Task.Run(async () =>
            {
                await Task.Delay(50);
                _activeRequests.TryRemove(request.Routing.RequestId, out _);
                timeoutCts.Dispose();
            });
        });
        ct = timeoutCts.Token;

        BusInvokeRequestAckDto ack;
        try
        {
            var responseRouting = request.Routing with { FromBusConnectionId = BusConnectionId, To = BusToChoice.ToBusConnection, ToBusConnectionId = request.Routing.FromBusConnectionId };
            var enumerable = Send_InvokeRequest_ToServiceAsync(request, timeoutCts, timeoutCts.Token);
            RegisterAsyncEnumerableArgument<PooledBuffer>(request.Routing, -1, enumerable, static item => item, timeoutCts);
            ack = new BusInvokeRequestAckDto(responseRouting, true, false, null);
            var properties = new BasicProperties { Type = InvokeRequestAckType, CorrelationId = correlationId };
            byte[] ackData = CreateInvokeRequestAckData(ack);
            await PublishRawAsync("", replyTo, ackData, timeoutCts.Token, correlationId, properties);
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
            var properties = new BasicProperties { Type = InvokeRequestDoneType, CorrelationId = correlationId };
            byte[] ackData = CreateInvokeRequestDoneData(done);
            await PublishRawAsync("", replyTo, ackData, timeoutCts.Token, correlationId, properties);
        }

    }
    private async Task HandleInvokeRequestCancelled(BusInvokeRequestCancelledDto request, CancellationToken token)
    {
        if (_activeRequests.TryGetValue(request.Routing.RequestId, out var cts) == false)
            return;

        await cts.CancelAsync();
    }

    private async Task StartStreamingConsumerAsync(CancellationToken ct)
    {
        var consumerChannel = await _connection!.CreateChannelAsync(cancellationToken: ct);
        try
        {
            var consumer = new AsyncEventingBasicConsumer(consumerChannel);
            consumer.ReceivedAsync += async (_, ea) =>
            {
                try
                {
                    var body = ea.Body.ToArray();
                    switch (ea.BasicProperties.Type)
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
                                    Exception: request.Cancelled ? null : new ExceptionDto("De streamingregistratie bestaat niet meer.", null, Environment.StackTrace),
                                    BinaryData: PooledBuffer.Empty);
                            }
                            try
                            {
                                if (!string.IsNullOrWhiteSpace(ea.BasicProperties.ReplyTo))
                                {
                                    var properties = new BasicProperties { Type = StreamingResponseType };
                                    var data = CreateStreamingResponseData(response);
                                    await PublishRawAsync("", ea.BasicProperties.ReplyTo, data, _lifetimeCts.Token, properties: properties);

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
                        default:
                            throw new InvalidOperationException($"Unknown streaming message type: {ea.BasicProperties.Type ?? "(null)"}");
                    }
                    await consumerChannel.BasicAckAsync(ea.DeliveryTag, multiple: false);
                }
                catch
                {
                    await consumerChannel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true);
                }
            };
            _streamingConsumerTag = await consumerChannel.BasicConsumeAsync(_streamingQueueName!, autoAck: false, consumer: consumer, cancellationToken: ct);
            _streamingConsumerChannel = consumerChannel;
        }
        catch { await consumerChannel.CloseAsync(); throw; }
    }

    // A stream producer can await an input-stream response while handling an output-stream request.
    // Separate consumers prevent that response from waiting behind the blocked request.
    private async Task StartStreamingResponseConsumerAsync(CancellationToken ct)
    {
        var channel = await _connection!.CreateChannelAsync(cancellationToken: ct);
        try
        {
            var consumer = new AsyncEventingBasicConsumer(channel);
            consumer.ReceivedAsync += async (_, ea) =>
            {
                try
                {
                    var offset = 0;
                    var response = BusStreamingResponseDtoSpanSerializer.ReadBusStreamingResponseDto(ea.Body.Span, ref offset, Config.MaxPackageSize ?? 512 * 1024);
                    await ReceiveStreamingResponseAsync(response, _lifetimeCts.Token);
                    await channel.BasicAckAsync(ea.DeliveryTag, multiple: false);
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "RabbitMQ streaming response failed");
                    await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false);
                }
            };
            _streamingResponseConsumerTag = await channel.BasicConsumeAsync(_streamingResponseQueueName!, autoAck: false, consumer: consumer, cancellationToken: ct);
            _streamingResponseConsumerChannel = channel;
        }
        catch { await channel.CloseAsync(); throw; }
    }

    private Task ReceiveStreamingResponseAsync(BusStreamingResponseDto response, CancellationToken ct)
    {
        var key = new RequestArgumentIndexStreamDto(response.Routing.RequestId, response.ArgumentIndex, response.StreamId);
        if (StreamingResponseHandlers.TryGetValue(key, out var handler)) handler(response);
        else response.Dispose();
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
        StreamingRequestHandlers.TryAdd(
            new RequestArgumentIndexDto(routing.RequestId, argumentIndex),
            new BusAsyncEnumerableRegistration<T>(
                async (activeStreams, streamId, cancelled, ct) =>
                {
                    var (enumerator, gate, linkedCts) = activeStreams.GetOrAdd(streamId, _ =>
                    {
                        var cts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token);
                        return new BusAsyncEnumerableRegistrationInstance<T>(
                            source.GetAsyncEnumerator(cts.Token),
                            new SemaphoreSlim(1, 1),
                            cts);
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
                            // HIER VANGEN WE DE BRON-CRASH OP (Universeel voor parameters én return streams!)
                            hasNext = !cancelled && await enumerator.MoveNextAsync();
                            if (hasNext)
                            {
                                currentItem = enumerator.Current;
                            }
                        }
                        catch (Exception ex2)
                        {
                            // De lokale bron-iterator klapt halverwege het yielden uit elkaar
                            hasNext = false;
                            ex = ex2;
                        }

                        // Als er een exception was, markeren we de dto direct als Completed met de ExceptionMessage
                        var isCompleted = !hasNext || cancelled || ex != null;

                        var response = new BusStreamingResponseDto(
                            routing,
                            argumentIndex,
                            streamId,
                            IsCompleted: isCompleted,
                            IsCancelled: cancelled,
                            ex == null ? null : new ExceptionDto(ex),
                            BinaryData: hasNext ? serializer(currentItem) : PooledBuffer.Empty
                        );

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
                    finally
                    {
                        if (entered)
                            gate.Release();
                    }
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

    public virtual Task OnDisconnectedAsync(CancellationToken ct) => Task.CompletedTask;
    public virtual Task OnRestoreSubscriptionsAsync(CancellationToken ct) => Task.CompletedTask;
    public abstract Task Send_FireAndForgetRequest_ToServiceAsync(BusSendRequestDto sendRequest, CancellationToken ct);
    public abstract Task Send_SendRequest_ToServiceAsync(BusSendRequestDto sendRequest, CancellationTokenSourceDispose timeoutCts);
    public abstract IAsyncEnumerable<PooledBuffer> Send_InvokeRequest_ToServiceAsync(BusInvokeRequestDto invokeRequest, CancellationTokenSourceDispose timeoutCts, CancellationToken ct);

    public async ValueTask DisposeAsync()
    {
        _lifetimeCts.Cancel();
        if (StartTask != null) await StartTask;
        await SubscriptionLock.WaitAsync();
        try
        {
            foreach (var registration in ServiceConsumers.Values) await StopConsumersAsync(registration, CancellationToken.None);
            ServiceConsumers.Clear();
        }
        finally { SubscriptionLock.Release(); }
        foreach (var registration in StreamingRequestHandlers.Values) await registration.DisposeAsync();
        StreamingRequestHandlers.Clear(); StreamingResponseHandlers.Clear();
        if (_streamingConsumerChannel != null)
        {
            if (_streamingConsumerTag != null) await _streamingConsumerChannel.BasicCancelAsync(_streamingConsumerTag, cancellationToken: CancellationToken.None);
            await _streamingConsumerChannel.CloseAsync();
        }
        if (_streamingResponseConsumerChannel != null)
        {
            if (_streamingResponseConsumerTag != null) await _streamingResponseConsumerChannel.BasicCancelAsync(_streamingResponseConsumerTag, cancellationToken: CancellationToken.None);
            await _streamingResponseConsumerChannel.CloseAsync();
        }
        if (_persistentPublishChannel != null) await _persistentPublishChannel.CloseAsync();
        if (_publishChannel != null) await _publishChannel.CloseAsync();
        if (_channel != null) await _channel.CloseAsync();
        if (_connection != null) await _connection.CloseAsync();
        _lifetimeCts.Dispose(); SubscriptionLock.Dispose(); PublishLock.Dispose();
        Initialized = false;
        GC.SuppressFinalize(this);
    }

    private sealed class ConsumerHandle(IChannel channel, string consumerTag)
    {
        public IChannel Channel { get; } = channel;
        public string ConsumerTag { get; } = consumerTag;
    }
    private sealed class ServiceConsumerRegistration
    {
        public HashSet<ServiceSubscriptionId> Subscriptions { get; } = [];
        public List<ConsumerHandle> Consumers { get; } = [];
    }
}