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
using StackExchange.Redis;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;

namespace gAPI.Core.ServiceBus.Redis;

public abstract class RedisBaseBusConnection(
#pragma warning disable CS9113
    IHostApplicationLifetime appLifetime,
#pragma warning restore CS9113
    ILoggerFactory loggerFactory,
    ServiceBusConfig config)
    : IBaseBusConnection, IAsyncDisposable
{
    private const byte SendAndForget = 1, Send = 2, Invoke = 3, Cancel = 4,
        SendAck = 5, InvokeAck = 6, InvokeDone = 7, StreamRequest = 8, StreamResponse = 9;
    private string Prefix => $"gapi:autobus:v1:{Database.Database}:";
    private const string PersistentGroup = "gapi";
    private readonly ILogger<RedisBaseBusConnection> Logger = loggerFactory.CreateLogger<RedisBaseBusConnection>();
    private readonly ConcurrentDictionary<RequestArgumentIndexStreamDto, Action<BusStreamingResponseDto>> StreamingResponseHandlers = [];
    private readonly ConcurrentDictionary<RequestArgumentIndexDto, IBusAsyncEnumerableRegistration> StreamingRequestHandlers = [];
    private readonly ConcurrentDictionary<ServiceId, ServiceRegistration> ServiceConsumers = [];
    private readonly ConcurrentDictionary<RequestId, CancellationTokenSourceDispose> _activeRequests = [];
    private readonly ConcurrentDictionary<RequestId, BusInvokeRequestDto> _activeInvokes = [];
    private readonly SemaphoreSlim ConnectionLock = new(1, 1);
    private readonly SemaphoreSlim SubscriptionLock = new(1, 1);
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly object StartLock = new();
    private Task? StartTask;
    private Task? MembershipWorker;
    private ConnectionMultiplexer? _connection;
    private IDatabase Database => _connection!.GetDatabase();
    private ISubscriber Subscriber => _connection!.GetSubscriber();
    public ServiceBusConfig Config { get; } = config;
    public BusConnectionId BusConnectionId { get; } = BusConnectionId.New();
    public bool Initialized { get; private set; }
    private int MaxPackageSize => Config.MaxPackageSize ?? 512 * 1024;
    private string StreamingChannel => Prefix + "stream:" + BusConnectionId;

    private string ServiceChannel(ServiceId id) => Prefix + "service:" + id;
    private string ConnectionChannel(ServiceId id) => ServiceChannel(id) + ":connection:" + BusConnectionId;
    private string MembershipKey(ServiceId id) => ServiceChannel(id) + ":members";
    private string PersistentKey(ServiceId id) => ServiceChannel(id) + ":persistent";
    private string SubscriptionChannel(ServiceId id, ServiceSubscriptionId subscription) => ServiceChannel(id) + ":subscription:" + subscription;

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
                if (Initialized && _connection?.IsConnected == true)
                    return;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is not NotSupportedException)
            {
                Logger.LogWarning(ex, "Redis connection unavailable; retrying.");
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
            var options = ConfigurationOptions.Parse(Config.ConnectionString);
            options.AbortOnConnectFail = true;
            options.BacklogPolicy = BacklogPolicy.FailFast;
            _connection = await ConnectionMultiplexer.ConnectAsync(options).WaitAsync(ct);
            try
            {
                if (_connection.GetEndPoints().Select(e => _connection.GetServer(e)).Any(server => server.ServerType == ServerType.Cluster))
                    throw new NotSupportedException("Redis Cluster is not supported by this AutoBus transport; configure a standalone Redis server.");
                await SubscribeAsync(StreamingChannel, ct);
                _connection.ConnectionRestored += (_, _) => _ = RestoreAsync();
                _connection.ConnectionFailed += (_, _) => _ = DisconnectedAsync();
                Initialized = true;
                MembershipWorker = RefreshMembershipAsync(_lifetimeCts.Token);
            }
            catch
            {
                await _connection.DisposeAsync();
                _connection = null;
                throw;
            }
        }
        finally { ConnectionLock.Release(); }
    }

    private async Task DisconnectedAsync()
    {
        if (_lifetimeCts.IsCancellationRequested) return;
        try
        {
            foreach (var request in _activeRequests.Values) await request.CancelAsync();
            await OnDisconnectedAsync(_lifetimeCts.Token);
        }
        catch (OperationCanceledException) when (_lifetimeCts.IsCancellationRequested) { }
        catch (Exception ex) { Logger.LogWarning(ex, "Redis disconnect cleanup failed."); }
    }

    private async Task RefreshMembershipAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                await SubscriptionLock.WaitAsync(ct);
                try
                {
                    if (_connection?.IsConnected == true)
                        foreach (var serviceId in ServiceConsumers.Keys)
                            await Database.SetAddAsync(MembershipKey(serviceId), ConnectionChannel(serviceId)).WaitAsync(ct);
                }
                finally { SubscriptionLock.Release(); }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { Logger.LogDebug(ex, "Redis AutoBus membership refresh failed."); }
        }
    }
    private async Task RestoreAsync()
    {
        try
        {
            await SubscriptionLock.WaitAsync(_lifetimeCts.Token);
            try
            {
                foreach (var serviceId in ServiceConsumers.Keys)
                    await Database.SetAddAsync(MembershipKey(serviceId), ConnectionChannel(serviceId));
            }
            finally { SubscriptionLock.Release(); }
            await OnRestoreSubscriptionsAsync(_lifetimeCts.Token);
        }
        catch (OperationCanceledException) when (_lifetimeCts.IsCancellationRequested) { }
        catch (Exception ex) { Logger.LogWarning(ex, "Redis service restoration failed"); }
    }

    private async Task SubscribeAsync(string channel, CancellationToken ct)
    {
        await Subscriber.SubscribeAsync(RedisChannel.Literal(channel), (redisChannel, value) => _ = ReceiveAsync(value)).WaitAsync(ct);
    }

    private static byte[] Frame(byte type, string replyTo, byte[] payload)
    {
        using var memory = new MemoryStream();
        using var writer = new BinaryWriter(memory, Encoding.UTF8, leaveOpen: true);
        writer.Write(type);
        writer.Write(replyTo);
        writer.Write(payload);
        return memory.ToArray();
    }

    private static (byte Type, string ReplyTo, byte[] Payload) Unframe(RedisValue value)
    {
        var bytes = (byte[]?)value ?? throw new InvalidDataException("Empty Redis bus message.");
        using var memory = new MemoryStream(bytes, writable: false);
        using var reader = new BinaryReader(memory, Encoding.UTF8);
        var type = reader.ReadByte();
        var replyTo = reader.ReadString();
        return (type, replyTo, reader.ReadBytes(checked((int)(memory.Length - memory.Position))));
    }

    private async Task PublishAsync(string channel, byte type, string replyTo, byte[] payload, CancellationToken ct)
    {
        await Subscriber.PublishAsync(RedisChannel.Literal(channel), Frame(type, replyTo, payload)).WaitAsync(ct);
    }

    private async Task<string?> PublishRequestAsync(BusRoutingDto routing, byte type, string replyTo, byte[] payload, CancellationToken ct)
    {
        await WaitForConnectionAsync(ct);
        var frame = Frame(type, replyTo, payload);
        string? destination;
        // Redis executes selection and publish atomically. One active subscriber receives a ToAny
        // request; stale registry entries left by crashed processes are removed when encountered.
        if (routing.To == BusToChoice.ToAny)
        {
            const string script = """
                while true do
                    local channel = redis.call('SRANDMEMBER', KEYS[1])
                    if not channel then return false end
                    if redis.call('PUBLISH', channel, ARGV[1]) > 0 then return channel end
                    redis.call('SREM', KEYS[1], channel)
                end
                """;
            var selected = await Database.ScriptEvaluateAsync(script, [MembershipKey(routing.ServiceId)], [frame]).WaitAsync(ct);
            destination = selected.IsNull ? null : (string?)selected;
        }
        else
        {
            destination = routing.To switch
            {
                BusToChoice.ToAll => ServiceChannel(routing.ServiceId) + ":all",
                BusToChoice.ToBusConnection => ServiceChannel(routing.ServiceId) + ":connection:" + routing.ToBusConnectionId,
                BusToChoice.ToServiceSubscription => SubscriptionChannel(routing.ServiceId, routing.ToServiceSubscriptionId!),
                _ => throw new ArgumentOutOfRangeException(nameof(routing))
            };
            var receivers = await Subscriber.PublishAsync(RedisChannel.Literal(destination), frame).WaitAsync(ct);
            if (receivers == 0) destination = null;
        }
        if (destination is null && routing.ThrowIfNoReceiver)
            throw new InvalidOperationException($"No Redis AutoBus receiver for {routing.ServiceId}.");
        return destination;
    }

    public async Task SendFireAndForgetAsync(BusRoutingDto routing, PooledBuffer data, CancellationToken ct)
    {
        if (routing.deliveryMode == DeliveryMode.Persistent) throw new InvalidOperationException("Persistent delivery requires Task.");
        await PublishRequestAsync(routing, SendAndForget, "", CreateSendRequestData(new(routing, data)), ct);
    }

    public async Task SendAsync(BusRoutingDto routing, PooledBuffer data, CancellationTokenSourceDispose timeoutCts)
    {
        var ct = timeoutCts.Token;
        if (routing.deliveryMode == DeliveryMode.Persistent)
        {
            await PublishPersistentAsync(routing, data, ct);
            return;
        }
        if (routing.To == BusToChoice.ToAll) throw new NotSupportedException("RPC via ToAll is not supported. Use ToAny.");
        await WaitForConnectionAsync(ct);
        var replyTo = Prefix + "reply:" + BusConnectionId + ":" + routing.RequestId;
        var completion = new TaskCompletionSource<BusSendRequestDoneDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Subscriber.SubscribeAsync(RedisChannel.Literal(replyTo), (_, value) =>
        {
            try
            {
                var message = Unframe(value);
                if (message.Type != SendAck) return;
                var offset = 0;
                completion.TrySetResult(BusSendRequestDoneDtoSpanSerializer.ReadBusSendRequestDoneDto(message.Payload, ref offset, MaxPackageSize));
            }
            catch (Exception ex) { completion.TrySetException(ex); }
        }).WaitAsync(ct);
        string? destination = null;
        try
        {
            destination = await PublishRequestAsync(routing, Send, replyTo, CreateSendRequestData(new(routing, data)), ct);
            if (destination == null) return;
            var ack = await completion.Task.WaitAsync(ct);
            if (ack.Exception != null) throw new RemoteException(ack.Exception);
            if (ack.Cancelled) throw new OperationCanceledException(ct);
        }
        finally
        {
            if (ct.IsCancellationRequested && destination != null)
                await TryCancelAsync(destination, routing);
            await Subscriber.UnsubscribeAsync(RedisChannel.Literal(replyTo));
        }
    }

    public async IAsyncEnumerable<PooledBuffer> InvokeAsync(BusRoutingDto routing, PooledBuffer data, CancellationTokenSourceDispose timeoutCts, [EnumeratorCancellation] CancellationToken ct)
    {
        if (routing.deliveryMode == DeliveryMode.Persistent) throw new InvalidOperationException("Persistent delivery cannot stream or return a value.");
        if (routing.To == BusToChoice.ToAll) throw new NotSupportedException("RPC via ToAll is not supported. Use ToAny.");
        await WaitForConnectionAsync(ct);
        var replyTo = Prefix + "reply:" + BusConnectionId + ":" + routing.RequestId;
        var completion = new TaskCompletionSource<BusInvokeRequestAckDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Subscriber.SubscribeAsync(RedisChannel.Literal(replyTo), (_, value) =>
        {
            try
            {
                var message = Unframe(value);
                var offset = 0;
                if (message.Type == InvokeAck)
                    completion.TrySetResult(BusInvokeRequestAckDtoSpanSerializer.ReadBusInvokeRequestAckDto(message.Payload, ref offset, MaxPackageSize));
                else if (message.Type == InvokeDone)
                {
                    var done = BusInvokeRequestDoneDtoSpanSerializer.ReadBusInvokeRequestDoneDto(message.Payload, ref offset, MaxPackageSize);
                    if (done.Exception != null) completion.TrySetException(new RemoteException(done.Exception));
                    else completion.TrySetCanceled(ct);
                }
            }
            catch (Exception ex) { completion.TrySetException(ex); }
        }).WaitAsync(ct);
        string? destination = null;
        try
        {
            destination = await PublishRequestAsync(routing, Invoke, replyTo, CreateInvokeRequestData(new(routing, data)), ct);
            if (destination == null) yield break;
            var ack = await completion.Task.WaitAsync(ct);
            var streamId = StreamId.New();
            var responseKey = new RequestArgumentIndexStreamDto(ack.Routing.RequestId, -1, streamId);
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var responseCompletion = new TaskCompletionSource<BusStreamingResponseDto>(TaskCreationOptions.RunContinuationsAsynchronously);
                    StreamingResponseHandlers[responseKey] = message =>
                    {
                        if (!responseCompletion.TrySetResult(message)) message.Dispose();
                    };
                    await SendStreamingRequestAsync(ack.Routing, -1, streamId, false, ct);
                    timeoutCts.Reset();
                    var response = await responseCompletion.Task.WaitAsync(ct);
                    if (response.Exception != null)
                    {
                        response.Dispose();
                        throw new RemoteException(response.Exception);
                    }
                    if (response.IsCompleted || response.IsCancelled)
                    {
                        response.Dispose();
                        yield break;
                    }
                    yield return response.BinaryData;
                }
            }
            finally
            {
                StreamingResponseHandlers.TryRemove(responseKey, out _);
                try { await SendStreamingRequestAsync(ack.Routing, -1, streamId, true, CancellationToken.None); }
                catch (Exception ex) { Logger.LogDebug(ex, "Redis stream cancellation failed."); }
            }
        }
        finally
        {
            if (destination != null && ct.IsCancellationRequested) await TryCancelAsync(destination, routing);
            await Subscriber.UnsubscribeAsync(RedisChannel.Literal(replyTo));
        }
    }

    private async Task TryCancelAsync(string destination, BusRoutingDto routing)
    {
        try { await PublishAsync(destination, Cancel, "", CreateSendRequestCancelledData(new(routing, "Cancelled")), CancellationToken.None); }
        catch (Exception ex) { Logger.LogDebug(ex, "Redis cancellation failed."); }
    }

    protected async Task SendSubscribeAsync(object service, ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct)
    {
        await WaitForConnectionAsync(ct);
        await SubscriptionLock.WaitAsync(ct);
        try
        {
            if (!ServiceConsumers.TryGetValue(serviceId, out var registration))
            {
                registration = new ServiceRegistration(CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token));
                await SubscribeAsync(ConnectionChannel(serviceId), ct);
                await SubscribeAsync(ServiceChannel(serviceId) + ":all", ct);
                await Database.SetAddAsync(MembershipKey(serviceId), ConnectionChannel(serviceId)).WaitAsync(ct);
                ServiceConsumers[serviceId] = registration;
                registration.PersistentWorker = ConsumePersistentAsync(serviceId, registration.Cancellation.Token);
            }
            if (registration.Subscriptions.Add(subscriptionId))
                await SubscribeAsync(SubscriptionChannel(serviceId, subscriptionId), ct);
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
            if (!ServiceConsumers.TryGetValue(serviceId, out var registration) || !registration.Subscriptions.Remove(subscriptionId)) return;
            await Subscriber.UnsubscribeAsync(RedisChannel.Literal(SubscriptionChannel(serviceId, subscriptionId))).WaitAsync(ct);
            if (registration.Subscriptions.Count == 0)
            {
                ServiceConsumers.TryRemove(serviceId, out _);
                await StopRegistrationAsync(serviceId, registration);
            }
        }
        finally { SubscriptionLock.Release(); }
        if (service is IBusServiceSubscription subscription)
            await subscription.OnUnsubscribedAsync(serviceId, subscriptionId, ct);
    }

    private async Task StopRegistrationAsync(ServiceId serviceId, ServiceRegistration registration)
    {
        registration.Cancellation.Cancel();
        try { await registration.PersistentWorker; }
        catch (OperationCanceledException) { }
        foreach (var id in registration.Subscriptions)
            await Subscriber.UnsubscribeAsync(RedisChannel.Literal(SubscriptionChannel(serviceId, id)));
        await Database.SetRemoveAsync(MembershipKey(serviceId), ConnectionChannel(serviceId));
        await Subscriber.UnsubscribeAsync(RedisChannel.Literal(ConnectionChannel(serviceId)));
        await Subscriber.UnsubscribeAsync(RedisChannel.Literal(ServiceChannel(serviceId) + ":all"));
        registration.Cancellation.Dispose();
    }

    private async Task PublishPersistentAsync(BusRoutingDto routing, PooledBuffer data, CancellationToken ct)
    {
        if (routing.To != BusToChoice.ToAny) throw new InvalidOperationException("Persistent delivery requires ToAny.");
        await WaitForConnectionAsync(ct);
        // Only acknowledge durable standalone Redis storage. Do not silently downgrade in-memory,
        // everysec, evicting, or inaccessible CONFIG configurations to persistent delivery.
        try
        {
            var servers = _connection!.GetEndPoints().Select(e => _connection.GetServer(e)).Where(s => s.IsConnected && !s.IsReplica).ToArray();
            if (servers.Length != 1 || servers[0].ServerType != ServerType.Standalone)
                throw new NotSupportedException("Persistent Redis AutoBus currently requires a standalone Redis primary.");
            var server = servers[0];
            var aof = await server.ConfigGetAsync("appendonly").WaitAsync(ct);
            var fsync = await server.ConfigGetAsync("appendfsync").WaitAsync(ct);
            var eviction = await server.ConfigGetAsync("maxmemory-policy").WaitAsync(ct);
            var noFsync = await server.ConfigGetAsync("no-appendfsync-on-rewrite").WaitAsync(ct);
            if (aof.Single().Value != "yes" || fsync.Single().Value != "always" || eviction.Single().Value != "noeviction" || noFsync.Single().Value != "no")
                throw new NotSupportedException("Persistent Redis AutoBus requires appendonly yes, appendfsync always, maxmemory-policy noeviction and no-appendfsync-on-rewrite no.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not NotSupportedException)
        {
            throw new NotSupportedException("Cannot verify Redis persistence settings. Enable allowAdmin and grant CONFIG GET; persistent delivery was not attempted.", ex);
        }
        await Database.StreamAddAsync(PersistentKey(routing.ServiceId), "data", CreateSendRequestData(new(routing, data))).WaitAsync(ct);
    }

    private async Task ConsumePersistentAsync(ServiceId serviceId, CancellationToken ct)
    {
        var key = PersistentKey(serviceId);
        var consumer = BusConnectionId.Value;
        RedisValue claimCursor = "0-0";
        bool groupReady = false, preferPending = true;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!groupReady)
                {
                    if (!await Database.KeyExistsAsync(key).WaitAsync(ct))
                    {
                        await Task.Delay(500, ct);
                        continue;
                    }
                    try { await Database.StreamCreateConsumerGroupAsync(key, PersistentGroup, "0-0", createStream: false).WaitAsync(ct); }
                    catch (RedisServerException ex) when (ex.Message.StartsWith("BUSYGROUP", StringComparison.Ordinal)) { }
                    groupReady = true;
                }

                // Alternate pending and new entries, so a failed handler cannot starve new traffic.
                StreamEntry[] entries = [];
                if (!preferPending)
                    entries = await Database.StreamReadGroupAsync(key, PersistentGroup, consumer, ">", 1).WaitAsync(ct);
                if (entries.Length == 0)
                    entries = await Database.StreamReadGroupAsync(key, PersistentGroup, consumer, "0-0", 1).WaitAsync(ct);
                if (entries.Length == 0)
                {
                    var claimed = await Database.StreamAutoClaimAsync(key, PersistentGroup, consumer, 30000, claimCursor, 1).WaitAsync(ct);
                    entries = claimed.ClaimedEntries;
                    claimCursor = claimed.NextStartId;
                }
                if (entries.Length == 0)
                    entries = await Database.StreamReadGroupAsync(key, PersistentGroup, consumer, ">", 1).WaitAsync(ct);
                preferPending = !preferPending;
                if (entries.Length == 0) { await Task.Delay(150, ct); continue; }
                foreach (var entry in entries)
                {
                    var payload = (byte[]?)entry.Values.Single(v => v.Name == "data").Value ?? throw new InvalidDataException("Missing Redis persistent payload.");
                    var offset = 0;
                    using var request = BusSendRequestDtoSpanSerializer.ReadBusSendRequestDto(payload, ref offset, MaxPackageSize);
                    using var timeout = new CancellationTokenSourceDispose(request.Routing.Timeout, ct);
                    using var heartbeat = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                    var renew = RenewPersistentLeaseAsync(key, consumer, entry.Id, timeout, heartbeat.Token);
                    try
                    {
                        await Send_SendRequest_ToServiceAsync(request, timeout);
                        timeout.ThrowIfCancellationRequested();
                        // Acknowledgement and deletion happen together after the handler has succeeded,
                        // but only while this consumer still owns the pending message.
                        const string ackScript = """
                            local pending = redis.call('XPENDING', KEYS[1], ARGV[1], ARGV[3], ARGV[3], 1)
                            if #pending == 0 or pending[1][2] ~= ARGV[2] then return 0 end
                            redis.call('XACK', KEYS[1], ARGV[1], ARGV[3])
                            redis.call('XDEL', KEYS[1], ARGV[3])
                            return 1
                            """;
                        var ack = await Database.ScriptEvaluateAsync(ackScript, [key], [PersistentGroup, consumer, entry.Id]).WaitAsync(ct);
                        if ((int)ack != 1)
                            Logger.LogWarning("Redis persistent delivery ownership changed for {ServiceId}; acknowledgement skipped.", serviceId);
                    }
                    finally
                    {
                        await heartbeat.CancelAsync();
                        await renew;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                groupReady = false;
                Logger.LogWarning(ex, "Redis persistent delivery will retry for {ServiceId}", serviceId);
                try { await Task.Delay(1000, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            }
        }
    }

    private async Task RenewPersistentLeaseAsync(string key, string consumer, RedisValue entryId, CancellationTokenSourceDispose timeout, CancellationToken ct)
    {
        const string script = """
            local pending = redis.call('XPENDING', KEYS[1], ARGV[1], ARGV[3], ARGV[3], 1)
            if #pending == 0 or pending[1][2] ~= ARGV[2] then return 0 end
            redis.call('XCLAIM', KEYS[1], ARGV[1], ARGV[2], 0, ARGV[3], 'JUSTID')
            return 1
            """;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                var result = await Database.ScriptEvaluateAsync(script, [key], [PersistentGroup, consumer, entryId]).WaitAsync(ct);
                if ((int)result != 1)
                {
                    await timeout.CancelAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Redis persistent lease lost; cancelling this attempt.");
            await timeout.CancelAsync();
        }
    }

    private async Task ReceiveAsync(RedisValue value)
    {
        try
        {
            var message = Unframe(value);
            var offset = 0;
            switch (message.Type)
            {
                case SendAndForget:
                    using (var request = BusSendRequestDtoSpanSerializer.ReadBusSendRequestDto(message.Payload, ref offset, MaxPackageSize))
                    using (var timeout = new CancellationTokenSourceDispose(request.Routing.Timeout, _lifetimeCts.Token))
                        await Send_FireAndForgetRequest_ToServiceAsync(request, timeout.Token);
                    break;
                case Send:
                    using (var request = BusSendRequestDtoSpanSerializer.ReadBusSendRequestDto(message.Payload, ref offset, MaxPackageSize))
                        await HandleSendAsync(request, message.ReplyTo);
                    break;
                case Invoke:
                    await HandleInvokeAsync(BusInvokeRequestDtoSpanSerializer.ReadBusInvokeRequestDto(message.Payload, ref offset, MaxPackageSize), message.ReplyTo);
                    break;
                case Cancel:
                    var cancelled = BusSendRequestCancelledDtoSpanSerializer.ReadBusSendRequestCancelledDto(message.Payload, ref offset, MaxPackageSize);
                    if (_activeRequests.TryGetValue(cancelled.Routing.RequestId, out var active)) await active.CancelAsync();
                    break;
                case StreamRequest:
                    await HandleStreamingRequestAsync(BusStreamingRequestDtoSpanSerializer.ReadBusStreamingRequestDto(message.Payload, ref offset, MaxPackageSize), message.ReplyTo);
                    break;
                case StreamResponse:
                    var response = BusStreamingResponseDtoSpanSerializer.ReadBusStreamingResponseDto(message.Payload, ref offset, MaxPackageSize);
                    var key = new RequestArgumentIndexStreamDto(response.Routing.RequestId, response.ArgumentIndex, response.StreamId);
                    if (StreamingResponseHandlers.TryGetValue(key, out var handler)) handler(response);
                    else response.Dispose();
                    break;
                default:
                    throw new InvalidDataException("Unknown Redis AutoBus frame.");
            }
        }
        catch (OperationCanceledException) when (_lifetimeCts.IsCancellationRequested) { }
        catch (Exception ex) { Logger.LogError(ex, "Redis AutoBus message failed"); }
    }

    private async Task HandleSendAsync(BusSendRequestDto request, string replyTo)
    {
        using var timeout = new CancellationTokenSourceDispose(request.Routing.Timeout, _lifetimeCts.Token);
        _activeRequests[request.Routing.RequestId] = timeout;
        try
        {
            var routing = request.Routing with { FromBusConnectionId = BusConnectionId, To = BusToChoice.ToBusConnection, ToBusConnectionId = request.Routing.FromBusConnectionId };
            BusSendRequestDoneDto ack;
            try
            {
                await Send_SendRequest_ToServiceAsync(request, timeout);
                ack = new(routing, false, null);
            }
            catch (Exception ex) { ack = new(routing, false, new ExceptionDto(ex)); }
            await PublishAsync(replyTo, SendAck, "", CreateSendRequestAckData(ack), _lifetimeCts.Token);
        }
        finally { _activeRequests.TryRemove(request.Routing.RequestId, out _); }
    }

    private async Task HandleInvokeAsync(BusInvokeRequestDto request, string replyTo)
    {
        var timeout = new CancellationTokenSourceDispose(request.Routing.Timeout, _lifetimeCts.Token);
        _activeRequests[request.Routing.RequestId] = timeout;
        _activeInvokes[request.Routing.RequestId] = request;
        var routing = request.Routing with { FromBusConnectionId = BusConnectionId, To = BusToChoice.ToBusConnection, ToBusConnectionId = request.Routing.FromBusConnectionId };
        try
        {
            var sequence = Send_InvokeRequest_ToServiceAsync(request, timeout, timeout.Token);
            RegisterAsyncEnumerableArgument<PooledBuffer>(request.Routing, -1, sequence, static item => item, timeout);
            timeout.Register(() => CompleteInvokeAsync(request.Routing));
            var ack = new BusInvokeRequestAckDto(routing, true, false, null);
            await PublishAsync(replyTo, InvokeAck, "", CreateInvokeRequestAckData(ack), _lifetimeCts.Token);
        }
        catch (Exception ex)
        {
            var done = new BusInvokeRequestDoneDto(routing, false, new ExceptionDto(ex));
            await PublishAsync(replyTo, InvokeDone, "", CreateInvokeRequestDoneData(done), _lifetimeCts.Token);
            await CompleteInvokeAsync(request.Routing);
        }
    }

    private async Task CompleteInvokeAsync(BusRoutingDto routing)
    {
        if (_activeInvokes.TryRemove(routing.RequestId, out var request))
        {
            await UnRegisterAsyncEnumerableArgument(routing, -1);
            if (_activeRequests.TryRemove(routing.RequestId, out var timeout)) timeout.Dispose();
            request.Dispose();
        }
    }

    private Task SendStreamingRequestAsync(BusRoutingDto routing, int argumentIndex, StreamId streamId, bool cancelled, CancellationToken ct)
    {
        var request = new BusStreamingRequestDto(routing, argumentIndex, streamId, cancelled);
        return PublishAsync(Prefix + "stream:" + routing.FromBusConnectionId, StreamRequest, StreamingChannel, CreateStreamingRequestData(request), ct);
    }

    private async Task HandleStreamingRequestAsync(BusStreamingRequestDto request, string replyTo)
    {
        var key = new RequestArgumentIndexDto(request.Routing.RequestId, request.ArgumentIndex);
        if (_activeRequests.TryGetValue(request.Routing.RequestId, out var active)) active.Reset();
        BusStreamingResponseDto response;
        Func<Task>? onDone = null;
        if (StreamingRequestHandlers.TryGetValue(key, out var registration))
        {
            var result = await registration.Invoke(request.StreamId, request.Cancelled, _lifetimeCts.Token);
            response = result.Response;
            onDone = result.Action;
        }
        else
        {
            response = new(request.Routing, request.ArgumentIndex, request.StreamId, true, request.Cancelled,
                request.Cancelled ? null : new ExceptionDto("Stream registration no longer exists.", null, Environment.StackTrace), PooledBuffer.Empty);
        }
        using (response)
        {
            await PublishAsync(replyTo, StreamResponse, "", CreateStreamingResponseData(response), _lifetimeCts.Token);
            if (onDone != null) await onDone();
            if (response.IsCompleted || response.IsCancelled || response.Exception != null)
            {
                await UnRegisterAsyncEnumerableArgument(request.Routing, request.ArgumentIndex);
                if (request.ArgumentIndex == -1) await CompleteInvokeAsync(request.Routing);
            }
        }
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
                    if (cancelled && !activeStreams.ContainsKey(streamId))
                        return Completed(true, null);

                    var instance = activeStreams.GetOrAdd(streamId, _ =>
                    {
                        var linked = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token);
                        return new BusAsyncEnumerableRegistrationInstance<T>(
                            source.GetAsyncEnumerator(linked.Token),
                            new SemaphoreSlim(1, 1),
                            linked);
                    });
                    var (enumerator, gate, linkedCts) = instance;
                    if (cancelled)
                    {
                        try { await linkedCts.CancelAsync(); }
                        catch (ObjectDisposedException) { }
                    }

                    var entered = false;
                    try
                    {
                        await gate.WaitAsync(ct);
                        entered = true;
                        if (instance.IsDisposed) return Completed(cancelled, null);
                        if (!cancelled && await enumerator.MoveNextAsync())
                            return new BusAsyncEnumerableRegistrationResponse(new BusStreamingResponseDto(
                                routing, argumentIndex, streamId, false, false, null, serializer(enumerator.Current)), null);
                        await Cleanup();
                        return Completed(cancelled, null);
                    }
                    catch (OperationCanceledException ex)
                    {
                        await Cleanup();
                        return Completed(true, ex);
                    }
                    catch (Exception ex)
                    {
                        await Cleanup();
                        return Completed(false, ex);
                    }
                    finally
                    {
                        if (entered) gate.Release();
                    }

                    async Task Cleanup()
                    {
                        await instance.DisposeAsync(gateAlreadyHeld: entered);
                        instance.TryRemoveFrom(activeStreams, streamId);
                    }

                    BusAsyncEnumerableRegistrationResponse Completed(bool isCancelled, Exception? ex) =>
                        new(new BusStreamingResponseDto(routing, argumentIndex, streamId, true, isCancelled,
                            ex is null ? null : new ExceptionDto(ex), PooledBuffer.Empty), null);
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
        if (MembershipWorker != null) await MembershipWorker;
        await SubscriptionLock.WaitAsync();
        try
        {
            foreach (var (id, registration) in ServiceConsumers)
            {
                try { await StopRegistrationAsync(id, registration); }
                catch (Exception ex) { Logger.LogDebug(ex, "Redis subscription cleanup failed."); }
            }
            ServiceConsumers.Clear();
        }
        finally { SubscriptionLock.Release(); }
        foreach (var request in _activeInvokes.Values) await CompleteInvokeAsync(request.Routing);
        foreach (var registration in StreamingRequestHandlers.Values) await registration.DisposeAsync();
        StreamingRequestHandlers.Clear();
        StreamingResponseHandlers.Clear();
        if (_connection != null) await _connection.DisposeAsync();
        Initialized = false;
        _lifetimeCts.Dispose();
        SubscriptionLock.Dispose();
        ConnectionLock.Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed class ServiceRegistration(CancellationTokenSource cancellation)
    {
        public CancellationTokenSource Cancellation { get; } = cancellation;
        public HashSet<ServiceSubscriptionId> Subscriptions { get; } = [];
        public Task PersistentWorker { get; set; } = Task.CompletedTask;
    }
}
