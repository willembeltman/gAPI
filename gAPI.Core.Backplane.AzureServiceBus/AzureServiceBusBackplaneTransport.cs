using System.Security.Cryptography;
using System.Text;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using gAPI.Core.Server.Backplane;
using Microsoft.Extensions.DependencyInjection;

namespace gAPI.Core.Backplane.AzureServiceBus;

public static class AzureServiceBusBackplaneExtensions
{
    public static IServiceCollection AddAzureServiceBusBackplane(this IServiceCollection services, string connectionString, string clusterNamespace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(clusterNamespace);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(IBackplaneTransportFactory)))
            throw new InvalidOperationException("A realtime backplane provider has already been registered. Select exactly one.");
        services.AddSingleton<IBackplaneTransportFactory>(new AzureServiceBusBackplaneFactory(connectionString, clusterNamespace));
        return services;
    }
}

public sealed class AzureServiceBusBackplaneFactory(string connectionString, string clusterNamespace) : IBackplaneTransportFactory
{
    public IBackplaneTransport Create() => new AzureServiceBusBackplaneTransport(connectionString, clusterNamespace);
}

public sealed class AzureServiceBusBackplaneTransport(string connectionString, string clusterNamespace) : IBackplaneTransport
{
    // Standard Service Bus limits the whole encoded message to 256 KiB. Reserve space for AMQP metadata.
    public const int MaxPayloadSize = 240 * 1024;
    private readonly string Topic = "gapi-bp-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(clusterNamespace)))[..32].ToLowerInvariant();
    private readonly string Subscription = "member-" + Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource Lifetime = new();
    private readonly TaskCompletionSource Disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim PublishLock = new(1, 1);
    private ServiceBusAdministrationClient? Administration;
    private ServiceBusClient? Client;
    private ServiceBusSender? Sender;
    private ServiceBusProcessor? Processor;
    private string? MemberId;
    private bool SubscriptionCreated;
    private int Disposed;

    public async Task ConnectAsync(string memberId, Func<string, byte[], CancellationToken, Task> receive, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(memberId);
        ArgumentNullException.ThrowIfNull(receive);
        if (MemberId != null) throw new InvalidOperationException("A fresh backplane transport is required on reconnect.");
        MemberId = memberId;
        // The local emulator exposes administration on port 5300, separate from messaging on 5672.
        var parts = connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries);
        var administrationConnectionString = parts.Any(p => p.Equals("UseDevelopmentEmulator=true", StringComparison.OrdinalIgnoreCase))
            ? string.Join(';', parts.Select(part => part.StartsWith("Endpoint=", StringComparison.OrdinalIgnoreCase)
                ? "Endpoint=" + new UriBuilder(part[9..]) { Port = 5300 }.Uri.AbsoluteUri
                : part)) + ";"
            : connectionString;
        Administration = new ServiceBusAdministrationClient(administrationConnectionString);
        // This is transient traffic; do not silently retry an ambiguously delivered send.
        Client = new ServiceBusClient(connectionString, new ServiceBusClientOptions
        {
            RetryOptions = new ServiceBusRetryOptions { MaxRetries = 0 }
        });
        if (!await Administration.TopicExistsAsync(Topic, ct))
        {
            try { await Administration.CreateTopicAsync(new CreateTopicOptions(Topic)
                { DefaultMessageTimeToLive = TimeSpan.FromSeconds(30) }, ct); }
            catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityAlreadyExists) { }
        }

        // Two exact correlation filters, no default wildcard. Native subscription isolates directed traffic.
        await Administration.CreateSubscriptionAsync(new CreateSubscriptionOptions(Topic, Subscription)
        {
            AutoDeleteOnIdle = TimeSpan.FromMinutes(5),
            DefaultMessageTimeToLive = TimeSpan.FromSeconds(30),
            DeadLetteringOnMessageExpiration = false
        }, TargetRule("broadcast", "broadcast"), ct);
        SubscriptionCreated = true;
        await Administration.CreateRuleAsync(Topic, Subscription, TargetRule("direct", MemberRoute(memberId)), ct);

        Sender = Client.CreateSender(Topic);
        Processor = Client.CreateProcessor(Topic, Subscription, new ServiceBusProcessorOptions
        {
            ReceiveMode = ServiceBusReceiveMode.ReceiveAndDelete,
            AutoCompleteMessages = false,
            MaxConcurrentCalls = 1,
            PrefetchCount = 0
        });
        Processor.ProcessMessageAsync += async args =>
        {
            if (Lifetime.IsCancellationRequested || Disconnected.Task.IsCompleted) return;
            try
            {
                if (!args.Message.ApplicationProperties.TryGetValue("gapiSender", out var value) || value is not string sender || sender.Length == 0)
                    throw new InvalidDataException("A backplane message did not include its sender.");
                await receive(sender, args.Message.Body.ToArray(), Lifetime.Token).ConfigureAwait(false);
            }
            catch (Exception) when (Lifetime.IsCancellationRequested) { }
            catch { Disconnected.TrySetResult(); }
        };
        Processor.ProcessErrorAsync += _ => { Disconnected.TrySetResult(); return Task.CompletedTask; };
        await Processor.StartProcessingAsync(ct);
    }

    private static string MemberRoute(string id) => "member." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));

    private static CreateRuleOptions TargetRule(string name, string target)
    {
        var filter = new CorrelationRuleFilter();
        filter.ApplicationProperties["gapiTarget"] = target;
        return new CreateRuleOptions(name, filter);
    }

    public async Task PublishAsync(string? targetMemberId, byte[] payload, CancellationToken ct)
    {
        if (payload.Length > MaxPayloadSize)
            throw new ArgumentOutOfRangeException(nameof(payload), $"Azure Service Bus backplane frame exceeds {MaxPayloadSize} bytes.");
        await PublishLock.WaitAsync(ct);
        try
        {
            if (Sender is not { } sender || MemberId is null || Disconnected.Task.IsCompleted)
                throw new IOException("Azure Service Bus backplane is disconnected.");
            var message = new ServiceBusMessage(payload) { TimeToLive = TimeSpan.FromSeconds(30) };
            message.ApplicationProperties["gapiTarget"] = targetMemberId == null ? "broadcast" : MemberRoute(targetMemberId);
            message.ApplicationProperties["gapiSender"] = MemberId;
            await sender.SendMessageAsync(message, ct);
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
            try { if (Processor != null) await Processor.DisposeAsync(); }
            catch { }
            try { if (Sender != null) await Sender.DisposeAsync(); }
            catch { }
            try { if (Client != null) await Client.DisposeAsync(); }
            catch { }
        }
        finally
        {
            // Unique subscription belongs only to this transport. On abrupt exit it auto-deletes.
            if (SubscriptionCreated && Administration != null)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await Administration.DeleteSubscriptionAsync(Topic, Subscription, cleanup.Token); }
                catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityNotFound) { }
                catch (OperationCanceledException) when (cleanup.IsCancellationRequested) { }
                // Broker unreachable: the temporary subscription will expire automatically.
                catch (ServiceBusException) { }
            }
            Lifetime.Dispose();
        }
    }
}
