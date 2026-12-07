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

public sealed class AutoPlaneNoReceiverTests : IClassFixture<AutoPlaneFabricFixture>
{
    private readonly AutoPlaneFabricFixture fixture;

    public AutoPlaneNoReceiverTests(AutoPlaneFabricFixture fixture)
    {
        this.fixture = fixture;
    }

    [Fact]
    public async Task ToAll_WithThrowIfNoReceiverFalse_ReturnsEmptyStream()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var results = new List<string>();

        await foreach (var result in fixture.PlaneContext.ApiPlane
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
            await foreach (var _ in fixture.PlaneContext.ApiPlane
                .ToAll(TimeSpan.FromSeconds(10))
                .InvokeList("no receiver", cts.Token))
            {
            }
        });
    }
}

public sealed class AutoPlaneFabricFixture : IAsyncLifetime
{
    private DistributedApplication? application;
    private IHost? clientHost;

    public IPlaneContext PlaneContext { get; private set; } = null!;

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
            ["ConnectionStrings:BackPlane"] = "Server=localhost;Port=30696"
        });
        hostBuilder.Services.AddAutoPlane(hostBuilder.Configuration);
        clientHost = hostBuilder.Build();

        await clientHost.StartAsync();

        var fabricClient = clientHost.Services.GetRequiredService<PlaneFabricClient>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (fabricClient.FabricConnectionId.Value < 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
        }

        PlaneContext = clientHost.Services.GetRequiredService<IPlaneContext>();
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
