using gAPI.Generated;
using gAPI.Core.Server.Fabric;
using gAPI.Test.AutoApiEndpoints.Server;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddAutoBus(builder.Configuration);
builder.Services.AddAutoApiServer(builder.Configuration);
builder.Services.AddAutoAuthServer(builder.Configuration);
builder.Services.AddSingleton<Cache>();

var app = builder.Build();
app.MapAutoApiServer();
app.MapAutoAuthServer();
app.MapGet("/test-process-id", () => Environment.ProcessId).AllowAnonymous();
app.MapGet("/test-bus-process-id", (IBusContext bus, CancellationToken ct) => bus.ApiEndpointBus.ToAny().GetProcessId(ct)).AllowAnonymous();
await app.StartAsync();
var fabric = app.Services.GetRequiredService<FabricClient>();
if (!string.IsNullOrWhiteSpace(fabric.Config.FabricConnectionString))
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    while (fabric.FabricConnectionId.Value < 0 || !fabric.IsConnected)
        await Task.Delay(20, timeout.Token);
}
Console.WriteLine("SERVER READY");
await app.WaitForShutdownAsync();
