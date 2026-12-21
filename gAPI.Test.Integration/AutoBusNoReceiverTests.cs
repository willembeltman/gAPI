using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting;
using Aspire.Hosting.Testing;
using gAPI.Core.Helpers;
using gAPI.Core.Server.Fabric;
using gAPI.Generated;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace gAPI.Test.Integration;

[Collection(ExampleFabricCollection.Name)]
// Bus2 is implemented only by the MicroService2 example, which this AppHost does not start.
public sealed class AutoBusNoReceiverTests
{
    private readonly AutoBusFabricFixture fixture;

    public AutoBusNoReceiverTests(AutoBusFabricFixture fixture)
    {
        this.fixture = fixture;
    }

    [Fact]
    public async Task ToAll_WithThrowIfNoReceiverFalse_ReturnsEmptyStream()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var results = new List<string>();

        await foreach (var result in fixture.BusContext.Bus2
            .ToAll(TimeSpan.FromSeconds(10), throwIfNoReceiver: false)
            .InvokeList("no receiver", cts.Token))
        {
            results.Add(result);
        }

        Assert.Empty(results);
    }

    [Fact]
    public async Task ToAll_WithoutReceiverOption_ThrowsByDefault()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        await Assert.ThrowsAsync<RemoteException>(async () =>
        {
            await foreach (var _ in fixture.BusContext.Bus2
                .ToAll(TimeSpan.FromSeconds(10))
                .InvokeList("no receiver", cts.Token))
            {
            }
        });
    }
}

[CollectionDefinition(Name)]
public sealed class ExampleFabricCollection : ICollectionFixture<AutoBusFabricFixture>
{
    public const string Name = "Aspire example Fabric";
}

public sealed class AutoBusFabricFixture : IAsyncLifetime
{
    private DistributedApplication? application;
    private IHost? clientHost;

    public IBusContext BusContext { get; private set; } = null!;
    public gAPI.Core.Ids.FabricBusConnectionId BusFabricConnectionId =>
        clientHost!.Services.GetRequiredService<BusFabricClient>().FabricConnectionId;

    public async Task<Uri> GetWssServerAsync(CancellationToken ct)
    {
        await application!.ResourceNotifications.WaitForResourceAsync("wssserver", KnownResourceStates.Running, ct);
        return application.GetEndpoint("wssserver", "http");
    }

    public async Task WaitForWssLogAsync(string message, CancellationToken ct)
    {
        var logs = application!.Services.GetRequiredService<ResourceLoggerService>();
        var resource = application.Services.GetRequiredService<DistributedApplicationModel>().Resources.Single(r => r.Name == "wssserver");
        await foreach (var batch in logs.WatchAsync(resource).WithCancellation(ct))
        {
            if (batch.Any(log => log.Content.Contains(message, StringComparison.Ordinal)))
                return;
        }

        throw new InvalidOperationException("The WSS log ended before the expected event.");
    }

    public async Task<Uri> GetApiServerAsync(CancellationToken ct)
    {
        await application!.ResourceNotifications.WaitForResourceAsync("apiserver", KnownResourceStates.Running, ct);
        return application.GetEndpoint("apiserver", "http");
    }

    public async Task RestartFabricAsync(CancellationToken ct)
    {
        var commands = application!.Services.GetRequiredService<ResourceCommandService>();
        var result = await commands.ExecuteCommandAsync("backbus", KnownResourceCommands.RestartCommand, ct);
        Assert.True(result.Success, result.Message);
        await application.ResourceNotifications.WaitForResourceAsync("backbus", KnownResourceStates.Running, ct);
    }

    public async Task InitializeAsync()
    {
        var appHostBuilder = await DistributedApplicationTestingBuilder
            .CreateAsync<Projects.gAPI_Test_Integration_AppHost>();
        application = await appHostBuilder.BuildAsync();
        await application.StartAsync();

        var hostBuilder = Host.CreateApplicationBuilder();
        hostBuilder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["QueueName"] = "Standard",
            ["MaxBinaryItemBytes"] = (2 * 1024 * 1024).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["ConnectionStrings:ServiceBus"] = "Server=localhost;Port=30696"
        });
        hostBuilder.Services.AddAutoBus(hostBuilder.Configuration);
        clientHost = hostBuilder.Build();

        await clientHost.StartAsync();

        var fabricClient = clientHost.Services.GetRequiredService<BusFabricClient>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (fabricClient.FabricConnectionId.Value < 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
        }

        BusContext = clientHost.Services.GetRequiredService<IBusContext>();
    }

    public async Task DisposeAsync()
    {
        if (clientHost != null)
        {
            await clientHost.StopAsync();
            if (clientHost is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync();
            }
            else
            {
                clientHost.Dispose();
            }
        }

        if (application != null)
        {
            await application.DisposeAsync();
        }
    }
}
