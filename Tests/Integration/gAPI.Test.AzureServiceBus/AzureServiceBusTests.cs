using gAPI.Core.Attributes;
using gAPI.Core.Server.Config;
using gAPI.Core.ServiceBus.AzureServiceBus;
using gAPI.Generated;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Runtime.CompilerServices;
using Xunit;

namespace gAPI.Test.AzureServiceBus;

[GenerateBus]
public interface IAzureServiceBusRegressionBus
{
    Task<string> Echo(string value, CancellationToken ct);
    Task Receive(string value, CancellationToken ct);
    void Signal(string value);
    IAsyncEnumerable<string> EchoStream(IAsyncEnumerable<string> values, CancellationToken ct);
}

public sealed class Receiver(string name) : IAzureServiceBusRegressionBus
{
    public TaskCompletionSource<string> Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<string> Signalled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<string> Echo(string value, CancellationToken ct) => Task.FromResult(name + ":" + value);
    public Task Receive(string value, CancellationToken ct) { Received.TrySetResult(value); return Task.CompletedTask; }
    public void Signal(string value) => Signalled.TrySetResult(value);
    public async IAsyncEnumerable<string> EchoStream(IAsyncEnumerable<string> values, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var value in values.WithCancellation(ct)) yield return name + ":" + value;
    }
}

public sealed class AzureServiceBusFactAttribute : FactAttribute
{
    public AzureServiceBusFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GAPI_AZURE_SERVICEBUS_TEST_CONNECTION")))
            Skip = "Set GAPI_AZURE_SERVICEBUS_TEST_CONNECTION to run against an isolated Azure Service Bus namespace or emulator.";
    }
}

public sealed class AzureServiceBusTests
{
    [Fact]
    public void GeneratorSelectsAzureServiceBus() => Assert.True(typeof(AzureBaseBusConnection).IsAssignableFrom(typeof(BusConnection)));

    [AzureServiceBusFact]
    public async Task GeneratedBusSupportsRequestsTargetingFanoutAndStreaming()
    {
        var uri = Environment.GetEnvironmentVariable("GAPI_AZURE_SERVICEBUS_TEST_CONNECTION")!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        using var sender = CreateHost(uri);
        using var first = CreateHost(uri);
        using var second = CreateHost(uri);
        await sender.StartAsync(ct); await first.StartAsync(ct); await second.StartAsync(ct);
        var senderConnection = sender.Services.GetRequiredService<IBusConnection>();
        var firstConnection = first.Services.GetRequiredService<IBusConnection>();
        var secondConnection = second.Services.GetRequiredService<IBusConnection>();
        await Task.WhenAll(senderConnection.WaitForConnectionAsync(ct), firstConnection.WaitForConnectionAsync(ct), secondConnection.WaitForConnectionAsync(ct));
        var firstReceiver = new Receiver("first"); var secondReceiver = new Receiver("second");
        var firstSubscriptions = await firstConnection.SubscribeAsync(firstReceiver, ct);
        await secondConnection.SubscribeAsync(secondReceiver, ct);
        var bus = sender.Services.GetRequiredService<IAzureServiceBusRegressionBusContext>();
        var any = bus.ToAny(TimeSpan.FromSeconds(10));
        Assert.Contains(await any.Echo("hello", ct), new[] { "first:hello", "second:hello" });
        var targeted = bus.ToBusConnection(firstConnection.BusConnectionId, TimeSpan.FromSeconds(10));
        Assert.Equal("first:hello", await targeted.Echo("hello", ct));
        var subscribed = bus.ToServiceSubscription(firstSubscriptions.Single().ServiceSubscriptionId, TimeSpan.FromSeconds(10));
        Assert.Equal("first:subscription", await subscribed.Echo("subscription", ct));
        await targeted.Receive("ack", ct);
        Assert.Equal("ack", await firstReceiver.Received.Task.WaitAsync(ct));
        bus.ToAll(TimeSpan.FromSeconds(10)).Signal("fanout");
        Assert.Equal("fanout", await firstReceiver.Signalled.Task.WaitAsync(ct));
        Assert.Equal("fanout", await secondReceiver.Signalled.Task.WaitAsync(ct));
        var output = new List<string>();
        await foreach (var item in targeted.EchoStream(Inputs(), ct).WithCancellation(ct)) output.Add(item);
        Assert.Equal(new[] { "first:one", "first:two" }, output);
        var additionalReceiver = new Receiver("additional");
        var additionalSubscriptions = await firstConnection.SubscribeAsync(additionalReceiver, ct);
        var additional = bus.ToServiceSubscription(additionalSubscriptions.Single().ServiceSubscriptionId, TimeSpan.FromSeconds(10));
        Assert.Equal("additional:target", await additional.Echo("target", ct));
        await firstConnection.UnsubscribeAsync(firstReceiver, ct);
        Assert.Equal("additional:still subscribed", await additional.Echo("still subscribed", ct));
        await firstConnection.UnsubscribeAsync(additionalReceiver, ct);
        await secondConnection.UnsubscribeAsync(secondReceiver, ct);
        await sender.StopAsync(ct); await first.StopAsync(ct); await second.StopAsync(ct);
    }
    private static IHost CreateHost(string uri)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddAutoBus(new ServiceBusConfig(512 * 1024, uri));
        return builder.Build();
    }
    private static async IAsyncEnumerable<string> Inputs() { yield return "one"; await Task.Yield(); yield return "two"; }
}

