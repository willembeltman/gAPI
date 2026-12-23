using gAPI.Generated;
using gAPI.Test.AutoWss.Server;
using gAPI.Test.AutoWss.Shared;
using gAPI.Core.Server.Fabric;
using Microsoft.EntityFrameworkCore;
using gAPI.Core.Server.Entities;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddAutoBus(builder.Configuration);
builder.Services.AddAutoWssServer(builder.Configuration);
builder.Services.AddAutoAuthServer(builder.Configuration);

var app = builder.Build();
app.MapAutoWssServer();
app.MapAutoAuthServer();
// Local test-only diagnostics reproduce the original standalone analytics assertions.
app.MapGet("/test/health", (FabricClient fabric) => fabric.Config.FabricConnectionString == null || fabric.IsConnected ? Results.Ok() : Results.StatusCode(503));
app.MapGet("/test/diagnostics", async (FabricClient fabric, IDbContextFactory<AuthenticationDbContext<AuthUser>> factory, CancellationToken ct) =>
{
    var sample = fabric.ApiTraffic.Capture(1);
    await using var db = await factory.CreateDbContextAsync(ct);
    var rows = await db.UserIpSessionTokenRouteRequests.Include(x => x.UserIpSessionTokenRoute).ThenInclude(x => x!.Route).ToListAsync(ct);
    return Results.Json(new { Traffic = sample, Requests = rows.Select(x => new { x.Method, x.Count, Route = x.UserIpSessionTokenRoute?.Route?.RouteName }) });
});
app.MapGet("/test/topology", async (FabricClient fabric, IEndpointBus bus, CancellationToken ct) => new { Topology = (fabric.Config.FabricConnectionString is null ? "Local" : "Fabric") + "/Bus", BusProcess = await bus.GetProcessId(ct), ServerProcess = Environment.ProcessId });
app.MapGet("/test/receipt", (IEndpointBus bus, CancellationToken ct) => bus.GetLastMessage(ct));
await app.RunAsync();
