using System.Security.Cryptography;
using System.Text;
using gAPI.Core.Server.Backplane;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace gAPI.Core.Backplane.Redis;

public static class RedisBackplaneExtensions
{
    public static IServiceCollection AddRedisBackplane(this IServiceCollection services, string connectionString, string clusterNamespace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(clusterNamespace);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(IBackplaneTransportFactory)))
            throw new InvalidOperationException("A realtime backplane provider has already been registered. Select exactly one.");
        services.AddSingleton<IBackplaneTransportFactory>(new RedisBackplaneFactory(connectionString, clusterNamespace));
        return services;
    }
}

public sealed class RedisBackplaneFactory(string connectionString, string clusterNamespace) : IBackplaneTransportFactory
{
    public IBackplaneTransport Create() => new RedisBackplaneTransport(connectionString, clusterNamespace);
}

public sealed class RedisBackplaneTransport(string connectionString, string clusterNamespace) : IBackplaneTransport
{
    // One receive channel for both directed and broadcast messages preserves publication order without sending targeted traffic to other members.
    // The sorted set contains only leased channel names, not application messages.
    private const string RefreshLease = """
        local now = redis.call('TIME')
        local millis = now[1] * 1000 + math.floor(now[2] / 1000)
        redis.call('ZREMRANGEBYSCORE', KEYS[1], '-inf', millis)
        redis.call('ZADD', KEYS[1], millis + 15000, ARGV[1])
        redis.call('PEXPIRE', KEYS[1], 30000)
        return 1
        """;
    private const string Broadcast = """
        local now = redis.call('TIME')
        local millis = now[1] * 1000 + math.floor(now[2] / 1000)
        redis.call('ZREMRANGEBYSCORE', KEYS[1], '-inf', millis)
        local members = redis.call('ZRANGE', KEYS[1], 0, -1)
        for _, channel in ipairs(members) do redis.call('PUBLISH', channel, ARGV[1]) end
        return #members
        """;

    private readonly string Namespace = "gapi:backplane:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(clusterNamespace)));
    private readonly CancellationTokenSource Lifetime = new();
    private readonly TaskCompletionSource Disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim PublishLock = new(1, 1);
    private ConnectionMultiplexer? Connection;
    private IDatabase? Database;
    private ISubscriber? Subscriber;
    private ChannelMessageQueue? Queue;
    private Task? LeaseTask;
    private string? MemberId;
    private string? MemberChannel;
    private int Disposed;

    public async Task ConnectAsync(string memberId, Func<string, byte[], CancellationToken, Task> receive, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(memberId);
        ArgumentNullException.ThrowIfNull(receive);
        if (MemberId != null) throw new InvalidOperationException("A fresh backplane transport is required on reconnect.");
        MemberId = memberId;
        MemberChannel = ChannelName(memberId);
        var options = ConfigurationOptions.Parse(connectionString);
        options.AbortOnConnectFail = true;
        options.BacklogPolicy = BacklogPolicy.FailFast;

        // StackExchange.Redis ConnectAsync has no cancellation overload. If canceled, clean up a late connection.
        var connectTask = ConnectionMultiplexer.ConnectAsync(options);
        try { Connection = await connectTask.WaitAsync(ct); }
        catch (OperationCanceledException)
        {
            _ = connectTask.ContinueWith(async task =>
            {
                if (task.Status == TaskStatus.RanToCompletion) await task.Result.DisposeAsync();
                else _ = task.Exception;
            }, TaskScheduler.Default).Unwrap();
            throw;
        }

        Connection.ConnectionFailed += (_, _) => Disconnected.TrySetResult();
        Database = Connection.GetDatabase(0);
        Subscriber = Connection.GetSubscriber();
        Queue = await Subscriber.SubscribeAsync(RedisChannel.Literal(MemberChannel)).WaitAsync(ct);
        Queue.OnMessage(async message =>
        {
            if (Lifetime.IsCancellationRequested || Disconnected.Task.IsCompleted) return;
            try
            {
                byte[] bytes = (byte[]?)message.Message ?? throw new InvalidDataException("Missing backplane payload.");
                using var buffer = new MemoryStream(bytes, writable: false);
                using var reader = new BinaryReader(buffer, Encoding.UTF8);
                var sender = reader.ReadString();
                if (sender.Length == 0) throw new InvalidDataException("Missing backplane sender.");
                await receive(sender, reader.ReadBytes(checked((int)(buffer.Length - buffer.Position))), Lifetime.Token).ConfigureAwait(false);
            }
            catch (Exception) when (Lifetime.IsCancellationRequested) { }
            catch { Disconnected.TrySetResult(); }
        });

        await RefreshAsync(ct);
        LeaseTask = RefreshLoopAsync();
    }

    private string ChannelName(string id) => Namespace + ":member:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
    private async Task RefreshAsync(CancellationToken ct)
    {
        await Database!.ScriptEvaluateAsync(RefreshLease, [Namespace + ":members"], [MemberChannel!]).WaitAsync(ct);
    }
    private async Task RefreshLoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        try
        {
            while (!Disconnected.Task.IsCompleted && await timer.WaitForNextTickAsync(Lifetime.Token))
                await RefreshAsync(Lifetime.Token);
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested) { }
        catch { Disconnected.TrySetResult(); }
    }

    public async Task PublishAsync(string? targetMemberId, byte[] payload, CancellationToken ct)
    {
        await PublishLock.WaitAsync(ct);
        try
        {
            if (Connection is not { IsConnected: true } || MemberId is null || Disconnected.Task.IsCompleted)
                throw new IOException("Redis backplane is disconnected.");

            using var buffer = new MemoryStream(payload.Length + 64);
            using (var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(MemberId);
                writer.Write(payload);
            }
            var envelope = buffer.ToArray();
            if (targetMemberId == null)
                await Database!.ScriptEvaluateAsync(Broadcast, [Namespace + ":members"], [envelope]).WaitAsync(ct);
            else
                await Subscriber!.PublishAsync(RedisChannel.Literal(ChannelName(targetMemberId)), envelope).WaitAsync(ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            Disconnected.TrySetResult();
            throw;
        }
        finally { PublishLock.Release(); }
    }

    public Task WaitForDisconnectAsync(CancellationToken ct) => Disconnected.Task.WaitAsync(ct);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref Disposed, 1) != 0) return;
        Lifetime.Cancel();
        Disconnected.TrySetResult();
        try
        {
            if (LeaseTask != null) await LeaseTask;
            if (Database != null && MemberChannel != null && Connection is { IsConnected: true })
            {
                try { await Database.SortedSetRemoveAsync(Namespace + ":members", MemberChannel).WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (RedisException) { }
                catch (TimeoutException) { }
            }
            if (Queue != null)
            {
                try { await Queue.UnsubscribeAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (RedisException) { }
                catch (TimeoutException) { }
            }
        }
        finally
        {
            if (Connection != null) await Connection.DisposeAsync();
            Lifetime.Dispose();
        }
    }
}
