using System.Collections.Concurrent;
using gAPI.Core.Dtos;
using gAPI.Core.Ids;
using gAPI.Core.Server.Collections;
using gAPI.Core.Server.Enums;
using gAPI.Core.Server.Fabric;
using Microsoft.Extensions.Logging;

namespace gAPI.Core.Server.Backplane;

// Every API instance routes its own outgoing calls. Brokers deliver transient frames;
// no central Fabric process is required. Membership is leased, not durable.
internal sealed class BrokerBackplane(
    IBackplaneTransport transport,
    string memberId,
    SessionCache sessions,
    int maxPackageSize,
    Func<byte[], CancellationToken, Task> receiveClientFrame,
    ILogger logger) : IAsyncDisposable
{
    enum Packet : byte { Hello, Heartbeat, Snapshot, Subscribe, Unsubscribe, Leave, HostFrame, Reply, GetSession, SessionResult, SubscribeConfirmed }
    sealed class Member
    {
        public DateTime LastSeen = DateTime.UtcNow;
        public Dictionary<ServiceSubscriptionId, SubscribeDto> Subscriptions = [];
    }
    sealed class Call(RoutingDto routing, bool invoke, string[] targets)
    {
        public RoutingDto Routing = routing;
        public bool Invoke = invoke;
        public HashSet<string> Targets = [.. targets];
        public Dictionary<string, InvokeRequestAckDto> Ready = [];
        public Dictionary<string, ExceptionDto?> Done = [];
        public Dictionary<StreamId, string> StreamRoutes = [];
        public DateTime Expires = DateTime.UtcNow + routing.Timeout;
        public bool ReadySent;
        public bool Cancelled;
        public void Touch() => Expires = DateTime.UtcNow + Routing.Timeout;
    }

    sealed class SessionQuery(HashSet<string> targets)
    {
        public HashSet<string> Targets = targets;
        public DateTime Expires = DateTime.UtcNow.AddSeconds(3);
    }

    sealed class PendingSubscription(SubscribeDto subscription, HashSet<string> targets)
    {
        public SubscribeDto Subscription = subscription;
        public HashSet<string> Targets = targets;
        public DateTime Expires = DateTime.UtcNow.AddSeconds(5);
    }
    readonly BackplaneFrames frames = new();
    readonly SemaphoreSlim gate = new(1,1);
    readonly Dictionary<string, Member> members = [];
    readonly Dictionary<ServiceSubscriptionId, SubscribeDto> subscriptions = [];
    readonly Dictionary<ServiceSubscriptionId, string> owners = [];
    readonly Dictionary<RequestId, Call> calls = [];
    readonly Dictionary<ServiceSubscriptionId, PendingSubscription> pendingSubscriptions = [];
    readonly ConcurrentDictionary<RequestId, (RoutingDto Routing, bool Invoke)> inboundCalls = [];
    readonly Dictionary<SessionId, SessionQuery> sessionQueries = [];
    readonly CancellationTokenSource lifetime = new();
    Task? heartbeat;
    int disposed;

    public async Task ConnectAsync(CancellationToken ct)
    {
        await transport.ConnectAsync(memberId, ReceiveAsync, ct);
        await PublishAsync(null, Packet.Hello, null, ct);
        heartbeat = HeartbeatAsync(lifetime.Token);
    }

    public async Task WaitForDisconnectAsync(CancellationToken ct)
    {
        var disconnected = transport.WaitForDisconnectAsync(ct);
        await await Task.WhenAny(disconnected, heartbeat ?? Task.Delay(Timeout.Infinite, ct));
    }

    static byte[] Encode(Packet kind, Action<BinaryWriter>? write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)kind);
        write?.Invoke(writer);
        return stream.ToArray();
    }
    static byte[] HostFrame(FabricHostToClientMessageEnum kind, Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        FabricConverter.WriteHostToClientMessageType(writer, kind);
        write(writer);
        return stream.ToArray();
    }

    async Task PublishAsync(string? target, Packet kind, Action<BinaryWriter>? write, CancellationToken ct)
    {
        var packet = Encode(kind, write);
        if (target == memberId)
        {
            await ReceivePacketAsync(memberId, packet, ct);
            return;
        }
        await frames.PublishAsync(transport, target, packet, ct);
    }

    Task DeliverAsync(FabricHostToClientMessageEnum kind, Action<BinaryWriter> write, CancellationToken ct)
        => receiveClientFrame(HostFrame(kind, write), ct);
    Task SendHostAsync(string target, FabricHostToClientMessageEnum kind, Action<BinaryWriter> write, CancellationToken ct)
        => PublishAsync(target, Packet.HostFrame, w => w.Write(HostFrame(kind, write)), ct);

    Task SnapshotAsync(string? target, CancellationToken ct) => PublishAsync(target, Packet.Snapshot, w =>
    {
        w.Write(subscriptions.Count);
        foreach (var s in subscriptions.Values) w.Write(s);
    }, ct);

    async Task ReceiveAsync(string sender, byte[] fragment, CancellationToken ct)
    {
        var packet = frames.Receive(sender, fragment);
        if (packet is null) return;
        await gate.WaitAsync(ct);
        try { await ReceivePacketAsync(sender, packet, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { logger.LogError(ex, "Realtime backplane message failed."); }
        finally { gate.Release(); }
    }

    async Task ReceivePacketAsync(string sender, byte[] packet, CancellationToken ct)
    {
        using var r = new BinaryReader(new MemoryStream(packet, false));
        var kind = (Packet)r.ReadByte();
        Member? peer = null;
        bool unknown = false;
        if (sender != memberId && kind != Packet.Leave)
        {
            unknown = !members.TryGetValue(sender, out peer);
            if (unknown) members.Add(sender, peer = new());
            peer!.LastSeen = DateTime.UtcNow;
        }
        switch (kind)
        {
            case Packet.Hello:
                if (peer != null) await SnapshotAsync(sender, ct);
                break;
            case Packet.Heartbeat:
                if (unknown)
                {
                    await SnapshotAsync(sender, ct);
                    await PublishAsync(sender, Packet.Hello, null, ct);
                }
                break;
            case Packet.Snapshot:
                if (peer != null)
                {
                    var count = r.ReadInt32();
                    if (count < 0 || count > 250000) throw new InvalidDataException("Invalid subscription count.");
                    var snapshot = new Dictionary<ServiceSubscriptionId, SubscribeDto>();
                    for (int i = 0; i < count; ++i)
                    {
                        var s = r.ReadSubscribeDto(maxPackageSize);
                        // A periodic snapshot cannot reclaim an ID explicitly subscribed on a newer host.
                        if (!owners.TryGetValue(s.ServiceSubscriptionId, out var owner) || owner == sender)
                        {
                            owners[s.ServiceSubscriptionId] = sender;
                            snapshot[s.ServiceSubscriptionId] = s;
                        }
                    }
                    foreach (var removed in peer.Subscriptions.Keys.Except(snapshot.Keys).ToArray())
                        if (owners.TryGetValue(removed, out var owner) && owner == sender) owners.Remove(removed);
                    peer.Subscriptions = snapshot;
                    if (unknown) await SnapshotAsync(sender, ct);
                }
                break;
            case Packet.Subscribe:
                if (peer != null)
                {
                    var s = r.ReadSubscribeDto(maxPackageSize);
                    ClaimSubscription(sender, s);
                    peer.Subscriptions[s.ServiceSubscriptionId] = s;
                    await PublishAsync(sender, Packet.SubscribeConfirmed, w => w.Write(s), ct);
                }
                break;
            case Packet.SubscribeConfirmed:
                var confirmation = r.ReadSubscribeDto(maxPackageSize);
                if (pendingSubscriptions.TryGetValue(confirmation.ServiceSubscriptionId, out var pending) &&
                    pending.Targets.Remove(sender) && pending.Targets.Count == 0)
                {
                    pendingSubscriptions.Remove(confirmation.ServiceSubscriptionId);
                    await DeliverAsync(FabricHostToClientMessageEnum.SubscribeAck, w => w.Write(new SubscribeAckDto(pending.Subscription, false, null)), ct);
                }
                break;
            case Packet.Unsubscribe:
                if (peer != null)
                {
                    var removed = r.ReadUnsubscribeDto(maxPackageSize).ServiceSubscriptionId;
                    peer.Subscriptions.Remove(removed);
                    if (owners.TryGetValue(removed,out var owner) && owner == sender) owners.Remove(removed);
                }
                break;
            case Packet.Leave:
                RemoveMember(sender);
                await FailMemberAsync(sender, ct);
                break;
            case Packet.HostFrame:
                await receiveClientFrame(packet[1..], ct);
                break;
            case Packet.Reply:
                await ProcessReplyAsync(sender, r, ct);
                break;
            case Packet.GetSession:
                var query = r.ReadSendGetSessionCookieDataDto(maxPackageSize);
                var found = sessions.TryConsume(query.SessionId, out var cookie);
                await PublishAsync(sender, Packet.SessionResult, w =>
                {
                    w.Write(found);
                    w.Write(new SendGetSessionCookieDataResponseDto(query.SessionId, cookie));
                }, ct);
                break;
            case Packet.SessionResult:
                var claimed = r.ReadBoolean();
                var result = r.ReadSendGetSessionCookieDataResponseDto(maxPackageSize);
                if (sessionQueries.TryGetValue(result.SessionId, out var q) && q.Targets.Remove(sender))
                {
                    if (claimed || q.Targets.Count == 0)
                    {
                        sessionQueries.Remove(result.SessionId);
                        await DeliverAsync(FabricHostToClientMessageEnum.GetSessionCookieDataResponse, w => w.Write(result), ct);
                    }
                }
                break;
        }
    }

    void ClaimSubscription(string member, SubscribeDto subscription)
    {
        var id = subscription.ServiceSubscriptionId;
        if (owners.TryGetValue(id, out var previous) && previous != member)
        {
            if (previous == memberId)
            {
                subscriptions.Remove(id);
                pendingSubscriptions.Remove(id);
            }
            else if (members.TryGetValue(previous, out var oldPeer))
                oldPeer.Subscriptions.Remove(id);
        }
        owners[id] = member;
    }

    void RemoveMember(string member)
    {
        if (!members.Remove(member, out var peer)) return;
        foreach (var id in peer.Subscriptions.Keys)
            if (owners.TryGetValue(id,out var owner) && owner == member) owners.Remove(id);
    }
    static bool Matches(SubscribeDto s, RoutingDto routing)
        => s.ServiceId == routing.ServiceId &&
            ((routing.UserId == null && routing.SessionId == null) ||
             (routing.UserId != null && routing.UserId == s.UserId) ||
             (routing.SessionId != null && routing.SessionId == s.SessionId));

    string[] Targets(RoutingDto routing)
    {
        var result = members.Where(x => x.Value.Subscriptions.Values.Any(s => Matches(s, routing))).Select(x => x.Key).ToList();
        if (subscriptions.Values.Any(s => Matches(s, routing))) result.Add(memberId);
        return result.ToArray();
    }

    // Decode the existing gAPI wire messages, leaving endpoint protocol and generators unchanged.
    public async Task SendFromClientAsync(byte[] frame, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            using var r = new BinaryReader(new MemoryStream(frame, false));
            var kind = FabricConverter.ReadClientToHostMessageType(r);
            switch (kind)
            {
                case FabricClientToHostMessageEnum.Subscribe:
                    var subscribe = r.ReadSubscribeDto(maxPackageSize);
                    ClaimSubscription(memberId, subscribe);
                    subscriptions[subscribe.ServiceSubscriptionId] = subscribe;
                    if (members.Count > 0) pendingSubscriptions[subscribe.ServiceSubscriptionId] = new(subscribe, [.. members.Keys]);
                    await PublishAsync(null, Packet.Subscribe, w => w.Write(subscribe), ct);
                    if (members.Count == 0)
                        await DeliverAsync(FabricHostToClientMessageEnum.SubscribeAck, w => w.Write(new SubscribeAckDto(subscribe,false,null)), ct);
                    break;
                case FabricClientToHostMessageEnum.Unsubscribe:
                    var unsubscribe = r.ReadUnsubscribeDto(maxPackageSize);
                    subscriptions.Remove(unsubscribe.ServiceSubscriptionId);
                    if (owners.TryGetValue(unsubscribe.ServiceSubscriptionId,out var owner) && owner == memberId) owners.Remove(unsubscribe.ServiceSubscriptionId);
                    pendingSubscriptions.Remove(unsubscribe.ServiceSubscriptionId);
                    await PublishAsync(null, Packet.Unsubscribe, w => w.Write(unsubscribe), ct);
                    await DeliverAsync(FabricHostToClientMessageEnum.UnsubscribeAck, w => w.Write(new UnsubscribeAckDto(unsubscribe,false,null)), ct);
                    break;
                case FabricClientToHostMessageEnum.UpdateSession:
                    var update = r.ReadUpdateSessionDto(maxPackageSize);
                    sessions.AddOrUpdate(update.SessionId, update.CookieData);
                    break;
                case FabricClientToHostMessageEnum.ClearSession:
                    var clear = r.ReadSendClearSessionDto(maxPackageSize);
                    sessions.Remove(clear.SessionId);
                    // A client may clear its handshake on a different node; no cookie data is broadcast.
                    await PublishAsync(null, Packet.Reply, w => w.Write(frame), ct);
                    break;
                case FabricClientToHostMessageEnum.GetSessionCookieData:
                    var get = r.ReadSendGetSessionCookieDataDto(maxPackageSize);
                    if (sessions.TryConsume(get.SessionId, out var cookie) || members.Count == 0)
                        await DeliverAsync(FabricHostToClientMessageEnum.GetSessionCookieDataResponse, w => w.Write(new SendGetSessionCookieDataResponseDto(get.SessionId,cookie)), ct);
                    else
                    {
                        sessionQueries[get.SessionId] = new([.. members.Keys]);
                        foreach (var target in sessionQueries[get.SessionId].Targets)
                            await PublishAsync(target, Packet.GetSession, w => w.Write(get), ct);
                    }
                    break;
                case FabricClientToHostMessageEnum.SendAndForgetRequest:
                    using (var send = r.ReadSendRequestDto(maxPackageSize))
                        foreach (var target in Targets(send.Routing))
                            await SendHostAsync(target,FabricHostToClientMessageEnum.FabricSendAndForgetRequest,w=>w.Write(send),ct);
                    break;
                case FabricClientToHostMessageEnum.SendRequest:
                    using (var send = r.ReadSendRequestDto(maxPackageSize))
                    {
                        var targets = Targets(send.Routing);
                        if (targets.Length == 0)
                        {
                            await DeliverAsync(FabricHostToClientMessageEnum.SendRequestDone,w=>w.Write(new SendRequestDoneDto(send.Routing,false,NoReceiver(send.Routing))),ct);
                            break;
                        }
                        calls[send.Routing.RequestId] = new(send.Routing,false,targets);
                        foreach(var target in targets) await SendHostAsync(target,FabricHostToClientMessageEnum.FabricSendRequest,w=>w.Write(send),ct);
                    }
                    break;
                case FabricClientToHostMessageEnum.InvokeRequest:
                    using (var invoke = r.ReadInvokeRequestDto(maxPackageSize))
                    {
                        var targets = Targets(invoke.Routing);
                        if (targets.Length == 0)
                        {
                            await DeliverAsync(FabricHostToClientMessageEnum.InvokeRequestAck,w=>w.Write(new InvokeRequestAckDto(invoke.Routing,false,false,NoReceiver(invoke.Routing))),ct);
                            break;
                        }
                        calls[invoke.Routing.RequestId] = new(invoke.Routing,true,targets);
                        foreach(var target in targets) await SendHostAsync(target,FabricHostToClientMessageEnum.FabricInvokeRequest,w=>w.Write(invoke),ct);
                    }
                    break;
                case FabricClientToHostMessageEnum.SendRequestCancelled:
                    var cancelSend = r.ReadSendRequestCancelledDto(maxPackageSize);
                    if(calls.Remove(cancelSend.Routing.RequestId,out var call))
                        foreach(var target in call.Targets) await SendHostAsync(target,FabricHostToClientMessageEnum.FabricSendRequestCancelled,w=>w.Write(cancelSend),ct);
                    break;
                case FabricClientToHostMessageEnum.InvokeRequestCancelled:
                    var cancelInvoke = r.ReadInvokeRequestCancelledDto(maxPackageSize);
                    if(calls.Remove(cancelInvoke.Routing.RequestId,out var invocation))
                        foreach(var target in invocation.Targets) await SendHostAsync(target,FabricHostToClientMessageEnum.FabricInvokeRequestCancelled,w=>w.Write(cancelInvoke),ct);
                    break;
                case FabricClientToHostMessageEnum.SendRequestDone:
                    var sendDone = r.ReadSendRequestDoneDto(maxPackageSize);
                    inboundCalls.TryRemove(sendDone.Routing.RequestId, out _);
                    await ReplyAsync(sendDone.Routing,frame,ct);
                    break;
                case FabricClientToHostMessageEnum.InvokeRequestAck:
                    var ack = r.ReadInvokeRequestAckDto(maxPackageSize);
                    await ReplyAsync(ack.Routing,frame,ct);
                    break;
                case FabricClientToHostMessageEnum.InvokeRequestDone:
                    var done = r.ReadInvokeRequestDoneDto(maxPackageSize);
                    inboundCalls.TryRemove(done.Routing.RequestId, out _);
                    await ReplyAsync(done.Routing,frame,ct);
                    break;
                case FabricClientToHostMessageEnum.StreamingRequest:
                    var request = r.ReadStreamingRequestDto(maxPackageSize);
                    if (request.Routing.From_FabricManagerId.Value == memberId && request.ArgumentIndex < 0)
                    {
                        if(calls.TryGetValue(request.Routing.RequestId,out var state) && state.StreamRoutes.TryAdd(request.StreamId,memberId))
                        {
                            state.Touch();
                            foreach(var target in state.Targets) await SendHostAsync(target,FabricHostToClientMessageEnum.StreamingRequest,w=>w.Write(request),ct);
                        }
                    }
                    else await ReplyAsync(request.Routing,frame,ct);
                    break;
                case FabricClientToHostMessageEnum.StreamingResponse:
                    using (var response = r.ReadStreamingResponseDto(maxPackageSize))
                    {
                        if(response.Routing.From_FabricManagerId.Value == memberId && response.ArgumentIndex >= 0)
                        {
                            if (calls.TryGetValue(response.Routing.RequestId,out var state) && state.StreamRoutes.Remove(response.StreamId,out var target))
                            {
                                state.Touch();
                                await SendHostAsync(target,FabricHostToClientMessageEnum.StreamingResponse,w=>w.Write(response),ct);
                            }
                        }
                        else await ReplyAsync(response.Routing,frame,ct);
                    }
                    break;
            }
        }
        finally { gate.Release(); }
    }

    Task ReplyAsync(RoutingDto routing, byte[] frame, CancellationToken ct)
        => PublishAsync(routing.From_FabricManagerId.Value, Packet.Reply, w=>w.Write(frame),ct);

    async Task ProcessReplyAsync(string sender, BinaryReader r, CancellationToken ct)
    {
        var kind = FabricConverter.ReadClientToHostMessageType(r);
        switch (kind)
        {
            case FabricClientToHostMessageEnum.ClearSession:
                if (sender != memberId) sessions.Remove(r.ReadSendClearSessionDto(maxPackageSize).SessionId);
                break;
            case FabricClientToHostMessageEnum.SendRequestDone:
                var sent = r.ReadSendRequestDoneDto(maxPackageSize);
                if(calls.TryGetValue(sent.Routing.RequestId,out var send) && !send.Invoke && send.Targets.Contains(sender))
                {
                    send.Touch(); send.Cancelled |= sent.Cancelled; send.Done[sender]=sent.Exception;
                    if(send.Done.Count == send.Targets.Count)
                    {
                        calls.Remove(sent.Routing.RequestId);
                        await DeliverAsync(FabricHostToClientMessageEnum.SendRequestDone,w=>w.Write(new SendRequestDoneDto(send.Routing,send.Cancelled,Combine(send.Done.Values))),ct);
                    }
                }
                break;
            case FabricClientToHostMessageEnum.InvokeRequestAck:
                var ack = r.ReadInvokeRequestAckDto(maxPackageSize);
                if(calls.TryGetValue(ack.Routing.RequestId,out var call) && call.Invoke && call.Targets.Contains(sender))
                {
                    call.Touch(); call.Cancelled |= ack.Cancelled; call.Ready[sender]=ack;
                    if(!call.ReadySent && call.Ready.Count == call.Targets.Count)
                    {
                        call.ReadySent=true;
                        bool ready = call.Ready.Values.Any(x=>x.EnumeratorCreated);
                        var ex=Combine(call.Ready.Values.Select(x=>x.Exception)) ?? (!ready ? NoReceiver(call.Routing) : null);
                        if (!ready || ex != null) calls.Remove(call.Routing.RequestId);
                        await DeliverAsync(FabricHostToClientMessageEnum.InvokeRequestAck,w=>w.Write(new InvokeRequestAckDto(call.Routing,ready,call.Cancelled,ex)),ct);
                    }
                }
                break;
            case FabricClientToHostMessageEnum.InvokeRequestDone:
                var done = r.ReadInvokeRequestDoneDto(maxPackageSize);
                if(calls.TryGetValue(done.Routing.RequestId,out var invoked) && invoked.Invoke && invoked.Targets.Contains(sender))
                {
                    invoked.Touch(); invoked.Cancelled |= done.Cancelled; invoked.Done[sender]=done.Exception;
                    if(invoked.Done.Count == invoked.Targets.Count)
                    {
                        calls.Remove(done.Routing.RequestId);
                        await DeliverAsync(FabricHostToClientMessageEnum.InvokeRequestDone,w=>w.Write(new InvokeRequestDoneDto(invoked.Routing,invoked.Cancelled,Combine(invoked.Done.Values))),ct);
                    }
                }
                break;
            case FabricClientToHostMessageEnum.StreamingRequest:
                var req = r.ReadStreamingRequestDto(maxPackageSize);
                if(req.ArgumentIndex >= 0 && calls.TryGetValue(req.Routing.RequestId,out var requesting) && requesting.Targets.Contains(sender))
                {
                    requesting.Touch();
                    if(requesting.StreamRoutes.TryAdd(req.StreamId,sender))
                        await DeliverAsync(FabricHostToClientMessageEnum.StreamingRequest,w=>w.Write(req),ct);
                }
                break;
            case FabricClientToHostMessageEnum.StreamingResponse:
                using (var res = r.ReadStreamingResponseDto(maxPackageSize))
                    if(res.ArgumentIndex < 0 && calls.TryGetValue(res.Routing.RequestId,out var responding) && responding.Targets.Contains(sender) && responding.StreamRoutes.Remove(res.StreamId,out var requester) && requester == memberId)
                    {
                        responding.Touch();
                        await DeliverAsync(FabricHostToClientMessageEnum.StreamingResponse,w=>w.Write(res),ct);
                    }
                break;
        }
    }

    static ExceptionDto? NoReceiver(RoutingDto routing) => routing.ThrowIfNoReceiver ? new("No backplane receivers found.") : null;
    static ExceptionDto? Combine(IEnumerable<ExceptionDto?> errors)
    {
        var values=errors.OfType<ExceptionDto>().ToArray();
        return values.Length == 0 ? null : new(string.Join("\n",values.Select(x=>x.Message)));
    }

    async Task FailAsync(Call call, string reason, CancellationToken ct)
    {
        calls.Remove(call.Routing.RequestId);
        var exception = new ExceptionDto(reason);
        if(call.Invoke)
        {
            if(!call.ReadySent)
                await DeliverAsync(FabricHostToClientMessageEnum.InvokeRequestAck,w=>w.Write(new InvokeRequestAckDto(call.Routing,false,false,exception)),ct);
            await DeliverAsync(FabricHostToClientMessageEnum.InvokeRequestDone,w=>w.Write(new InvokeRequestDoneDto(call.Routing,false,exception)),ct);
            foreach(var target in call.Targets)
                await SendHostAsync(target,FabricHostToClientMessageEnum.FabricInvokeRequestCancelled,w=>w.Write(new InvokeRequestCancelledDto(call.Routing,reason)),ct);
        }
        else
        {
            await DeliverAsync(FabricHostToClientMessageEnum.SendRequestDone,w=>w.Write(new SendRequestDoneDto(call.Routing,false,exception)),ct);
            foreach(var target in call.Targets)
                await SendHostAsync(target,FabricHostToClientMessageEnum.FabricSendRequestCancelled,w=>w.Write(new SendRequestCancelledDto(call.Routing,reason)),ct);
        }
    }
    internal void TrackInbound(RoutingDto routing, bool invoke) => inboundCalls.TryAdd(routing.RequestId, (routing, invoke));
    internal void EndInbound(RequestId requestId) => inboundCalls.TryRemove(requestId, out _);
    async Task FailMemberAsync(string sender,CancellationToken ct)
    {
        foreach(var call in calls.Values.Where(c=>c.Targets.Contains(sender)).ToArray())
            await FailAsync(call,"Backplane receiver disconnected.",ct);
        foreach(var call in inboundCalls.Values.Where(c=>c.Routing.From_FabricManagerId.Value == sender).ToArray())
        {
            if (!inboundCalls.TryRemove(call.Routing.RequestId, out _)) continue;
            if (call.Invoke)
                await DeliverAsync(FabricHostToClientMessageEnum.FabricInvokeRequestCancelled, w=>w.Write(new InvokeRequestCancelledDto(call.Routing,"Backplane caller disconnected.")),ct);
            else
                await DeliverAsync(FabricHostToClientMessageEnum.FabricSendRequestCancelled, w=>w.Write(new SendRequestCancelledDto(call.Routing,"Backplane caller disconnected.")),ct);
        }
        foreach (var pending in pendingSubscriptions.Values.Where(p=>p.Targets.Contains(sender)).ToArray())
        {
            if (!pending.Targets.Remove(sender) || pending.Targets.Count != 0) continue;
            pendingSubscriptions.Remove(pending.Subscription.ServiceSubscriptionId);
            await DeliverAsync(FabricHostToClientMessageEnum.SubscribeAck, w=>w.Write(new SubscribeAckDto(pending.Subscription,false,null)),ct);
        }
    }

    async Task HeartbeatAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        int ticks=0;
        try
        {
            while(await timer.WaitForNextTickAsync(ct))
            {
                await gate.WaitAsync(ct);
                try
                {
                    if(++ticks % 20 == 0)
                    {
                        sessions.Cleanup();
                        await SnapshotAsync(null,ct);
                    }
                    else if(ticks % 2 == 0) await PublishAsync(null,Packet.Heartbeat,null,ct);
                    var now=DateTime.UtcNow;
                    foreach(var peer in members.Where(x=>now-x.Value.LastSeen>TimeSpan.FromSeconds(10)).Select(x=>x.Key).ToArray())
                    {
                        RemoveMember(peer);
                        await FailMemberAsync(peer,ct);
                    }
                    foreach(var call in calls.Values.Where(c=>c.Expires<=now).ToArray())
                        await FailAsync(call,"Backplane request timed out.",ct);
                    foreach(var pending in pendingSubscriptions.Values.Where(p=>p.Expires<=now).ToArray())
                    {
                        var subscription = pending.Subscription;
                        pendingSubscriptions.Remove(subscription.ServiceSubscriptionId);
                        subscriptions.Remove(subscription.ServiceSubscriptionId);
                        if (owners.TryGetValue(subscription.ServiceSubscriptionId,out var owner) && owner == memberId) owners.Remove(subscription.ServiceSubscriptionId);
                        await PublishAsync(null,Packet.Unsubscribe,w=>w.Write(new UnsubscribeDto(subscription.ServiceSubscriptionId,subscription.ServiceId,subscription.UserId,subscription.SessionId)),ct);
                        await DeliverAsync(FabricHostToClientMessageEnum.SubscribeAck,w=>w.Write(new SubscribeAckDto(subscription,false,new ExceptionDto("Backplane subscription confirmation timed out."))),ct);
                    }
                    foreach(var query in sessionQueries.Where(x=>x.Value.Expires<=now).Select(x=>x.Key).ToArray())
                    {
                        sessionQueries.Remove(query);
                        await DeliverAsync(FabricHostToClientMessageEnum.GetSessionCookieDataResponse,w=>w.Write(new SendGetSessionCookieDataResponseDto(query,null)),ct);
                    }
                }
                finally{gate.Release();}
            }
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){}
    }

    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0) return;
        await lifetime.CancelAsync();
        if(heartbeat!=null) try{await heartbeat;}catch(Exception ex){logger.LogDebug(ex,"Backplane heartbeat stopped.");}
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try{await PublishAsync(null,Packet.Leave,null,timeout.Token);}catch(Exception ex){logger.LogDebug(ex,"Could not announce backplane departure.");}
        await transport.DisposeAsync();
        lifetime.Dispose();
    }
}
