using gAPI.Core.Client.Interfaces;
using gAPI.Core.Client.Sse;
using gAPI.Core.Ids;
using gAPI.Core.Interfaces;
using gAPI.Example.Shared.ApiPublic;
using gAPI.Generated;
using gAPI.Test.AutoApiEndpoints.BackplaneClient;
using gAPI.Test.Backplane;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddAutoApiClient(builder.Configuration);
builder.Services.AddAutoAuthClient(builder.Configuration);
using var host = builder.Build();
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
var ct = timeout.Token;
var suffix = Guid.NewGuid().ToString("N");
const string password = "Local-backplane-only!42";
var account = host.Services.GetRequiredService<IAccountServiceApi>();
var registered = await account.RegisterAsync("sse-" + suffix, suffix + "@example.test", password, password, ct);
Assert.True(registered.Success, registered.Error?.ToString());
await host.StartAsync(ct);
try
{

    var connection = Assert.IsAssignableFrom<SseClientConnection>(host.Services.GetRequiredService<ISseClientConnection>());
    var hub = host.Services.GetRequiredService<ProbeHub>();
    await ProbeClient.RunAsync(host.Services, builder.Configuration, Snapshot, hub.Messages.Reader, duplex: false, ct);

    ConnectionSnapshot? Snapshot()
    {
        if (!connection.ServiceClients.TryGetValue(new ServiceId(nameof(IApiHub)), out var subscription) || !subscription.Initialized)
            return null;
        return new(subscription.FabricManagerId!.Value, subscription.FabricConnectionId!.Value, subscription.ClientConnectionId!.Value);
    }
}
finally
{
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    await host.StopAsync(stop.Token);
}
