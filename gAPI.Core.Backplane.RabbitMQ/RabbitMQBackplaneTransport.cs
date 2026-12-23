using System.Security.Cryptography;
using System.Text;
using gAPI.Core.Server.Backplane;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace gAPI.Core.Backplane.RabbitMQ;

public static class RabbitMQBackplaneExtensions
{
    public static IServiceCollection AddRabbitMQBackplane(this IServiceCollection services, string connectionString, string clusterNamespace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(clusterNamespace);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(IBackplaneTransportFactory)))
            throw new InvalidOperationException("A realtime backplane provider has already been registered. Select exactly one.");
        services.AddSingleton<IBackplaneTransportFactory>(new RabbitMQBackplaneFactory(connectionString, clusterNamespace));
        return services;
    }
}

public sealed class RabbitMQBackplaneFactory(string connectionString, string clusterNamespace) : IBackplaneTransportFactory
{
    public IBackplaneTransport Create() => new RabbitMQBackplaneTransport(connectionString, clusterNamespace);
}

public sealed class RabbitMQBackplaneTransport(string connectionString, string clusterNamespace) : IBackplaneTransport
{
    private readonly string Exchange = "gapi.backplane." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(clusterNamespace)));
    private readonly CancellationTokenSource Lifetime = new();
    private readonly TaskCompletionSource Disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim PublishLock = new(1, 1);
    private IConnection? Connection;
    private IChannel? ConsumerChannel;
    private IChannel? PublisherChannel;
    private string? MemberId;
    private int Disposed;

    public async Task ConnectAsync(string memberId, Func<string, byte[], CancellationToken, Task> receive, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(memberId);
        ArgumentNullException.ThrowIfNull(receive);
        if (MemberId != null) throw new InvalidOperationException("A fresh backplane transport is required on reconnect.");
        MemberId = memberId;

        var factory = new ConnectionFactory
        {
            Uri = new Uri(connectionString),
            AutomaticRecoveryEnabled = false,
            ConsumerDispatchConcurrency = 1
        };
        Connection = await factory.CreateConnectionAsync(ct);
        Connection.ConnectionShutdownAsync += (_, _) => { Disconnected.TrySetResult(); return Task.CompletedTask; };
        ConsumerChannel = await Connection.CreateChannelAsync(cancellationToken: ct);
        PublisherChannel = await Connection.CreateChannelAsync(cancellationToken: ct);
        ConsumerChannel.ChannelShutdownAsync += (_, _) => { Disconnected.TrySetResult(); return Task.CompletedTask; };
        PublisherChannel.ChannelShutdownAsync += (_, _) => { Disconnected.TrySetResult(); return Task.CompletedTask; };

        await ConsumerChannel.ExchangeDeclareAsync(Exchange, ExchangeType.Direct, durable: false, autoDelete: false, cancellationToken: ct);
        var queue = await ConsumerChannel.QueueDeclareAsync(queue: "", durable: false, exclusive: true, autoDelete: true,
            arguments: new Dictionary<string, object?> { ["x-message-ttl"] = 30_000 }, cancellationToken: ct);
        await ConsumerChannel.QueueBindAsync(queue.QueueName, Exchange, "broadcast", cancellationToken: ct);
        await ConsumerChannel.QueueBindAsync(queue.QueueName, Exchange, MemberRoute(memberId), cancellationToken: ct);

        var consumer = new AsyncEventingBasicConsumer(ConsumerChannel);
        consumer.ReceivedAsync += async (_, delivery) =>
        {
            if (Lifetime.IsCancellationRequested || Disconnected.Task.IsCompleted) return;
            try
            {
                if (delivery.BasicProperties.AppId is not { Length: > 0 } sender)
                    throw new InvalidDataException("A backplane message did not include its sender.");
                await receive(sender, delivery.Body.ToArray(), Lifetime.Token).ConfigureAwait(false);
            }
            catch (Exception) when (Lifetime.IsCancellationRequested) { }
            catch { Disconnected.TrySetResult(); }
        };
        await ConsumerChannel.BasicConsumeAsync(queue.QueueName, autoAck: true, consumer, cancellationToken: ct);
    }

    private static string MemberRoute(string id) => "member." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));

    public async Task PublishAsync(string? targetMemberId, byte[] payload, CancellationToken ct)
    {
        await PublishLock.WaitAsync(ct);
        try
        {
            if (PublisherChannel is not { IsOpen: true } channel || MemberId is null || Disconnected.Task.IsCompleted)
                throw new IOException("RabbitMQ backplane is disconnected.");
            await channel.BasicPublishAsync(Exchange, targetMemberId == null ? "broadcast" : MemberRoute(targetMemberId),
                mandatory: false, basicProperties: new BasicProperties { AppId = MemberId, DeliveryMode = DeliveryModes.Transient },
                body: payload, cancellationToken: ct);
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
        // A broker shutdown may already have torn down a channel; still release every resource.
        try { if (ConsumerChannel != null) await ConsumerChannel.DisposeAsync(); }
        catch { }
        try { if (PublisherChannel != null) await PublisherChannel.DisposeAsync(); }
        catch { }
        try { if (Connection != null) await Connection.DisposeAsync(); }
        catch { }
        Lifetime.Dispose();
    }
}
