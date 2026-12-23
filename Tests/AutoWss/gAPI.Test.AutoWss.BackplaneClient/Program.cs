using gAPI.Core.Client.Interfaces;
using gAPI.Core.Client.Wss;
using gAPI.Core.Interfaces;
using gAPI.Example.Shared.WssPublic;
using gAPI.Generated;
using gAPI.Test.AutoWss.BackplaneClient;
using gAPI.Test.Backplane;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddAutoWssClient(builder.Configuration);
builder.Services.AddAutoAuthClient(builder.Configuration);
using var host = builder.Build();
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
var ct = timeout.Token;
var suffix = Guid.NewGuid().ToString("N");
const string password = "Local-backplane-only!42";
var registered = await host.Services.GetRequiredService<IAccountServiceApi>()
    .RegisterAsync("wss-" + suffix, suffix + "@example.test", password, password, ct);
Assert.True(registered.Success, registered.Error?.ToString());
await host.StartAsync(ct);
try
{
    var connection = Assert.IsAssignableFrom<WssClientConnection>(host.Services.GetRequiredService<IWssClientConnection>());
    await connection.WaitForConnectionAsync(ct);
    var hub = host.Services.GetRequiredService<ProbeHub>();
    await hub.Subscribed.Task.WaitAsync(ct);
    var auth = host.Services.GetRequiredService<IClientAuthenticatedHttpClient>();
    // For Probe, HTTP authentication deliberately points at B, the socket at A.
    // The WSS host A must recover the real session handshake stored by host B.
    Assert.Equal(auth.UserId!.Value, await host.Services.GetRequiredService<IWssApi>().GetAuthenticatedUserId(ct));
    Console.WriteLine("Real WSS authenticated session handoff passed");
    await ProbeClient.RunAsync(host.Services, builder.Configuration, Snapshot, hub.Messages.Reader, duplex: true, ct);

    ConnectionSnapshot? Snapshot() => connection.IsConnected && connection.ClientConnectionId.Value >= 0
        ? new(connection.FabricManagerId.Value, connection.FabricConnectionId.Value, connection.ClientConnectionId.Value, hub.SubscriptionGeneration)
        : null;
}
finally
{
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    await host.StopAsync(stop.Token);
}
