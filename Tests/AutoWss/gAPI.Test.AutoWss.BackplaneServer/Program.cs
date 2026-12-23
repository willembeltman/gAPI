using gAPI.Core.Helpers;
using gAPI.Core.Ids;
using gAPI.Core.Server.Entities;
using gAPI.Core.Server.Fabric;
using gAPI.Core.Server.Interfaces;
using gAPI.Generated;
using gAPI.Test.AutoWss.Server;
using gAPI.Test.Backplane;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
var provider = BackplaneTestSetup.Configure(builder);
builder.Services.AddAutoWssServer(builder.Configuration);
builder.Services.AddAutoAuthServer(builder.Configuration);

var app = builder.Build();
app.MapAutoWssServer();
app.MapAutoAuthServer();
BackplaneTestSetup.MapCommon(app, provider);
// The original full AutoWSS client runs unmodified against the first backend.
app.MapGet("/test/diagnostics", async (FabricClient fabric, IDbContextFactory<AuthenticationDbContext<AuthUser>> factory, CancellationToken ct) =>
{
    var sample = fabric.ApiTraffic.Capture(1);
    await using var db = await factory.CreateDbContextAsync(ct);
    var rows = await db.UserIpSessionTokenRouteRequests.Include(x => x.UserIpSessionTokenRoute)
        .ThenInclude(x => x!.Route).ToListAsync(ct);
    return Results.Json(new { Traffic = sample, Requests = rows.Select(x => new { x.Method, x.Count, Route = x.UserIpSessionTokenRoute?.Route?.RouteName }) });
});
app.MapGet("/test/receipt", () => WssApi.LastMessage);

app.MapGet("/test/backplane/route", async (string mode, string value,
    IServerAuthenticationService auth, IClientContext clients, CancellationToken ct) =>
{
    if (auth.UserId == null) return Results.Unauthorized();

    var timeOut = TimeSpan.FromSeconds(12);
    var hub = mode switch
    {
        "user" => clients.WssHub.ToUser(auth.UserId, timeOut),
        "all" => clients.WssHub.ToAll(timeOut),
        "missing" => clients.WssHub.ToSession(SessionId.New(), timeOut),
        _ => clients.WssHub.ToSession(auth.SessionId, timeOut)
    };
    var values = new List<string>();
    try
    {
        if (mode == "stream")
        {
            await foreach (var item in hub.InvokeList(value, ct)) values.Add(item);
        }
        else if (mode == "duplex")
        {
            await foreach (var item in hub.InvokeListWithList(Input(), ct)) values.Add(item);
        }
        else if (mode == "cancel")
        {
            await using var stream = hub.InvokeList(value, ct).GetAsyncEnumerator(ct);
            if (!await stream.MoveNextAsync())
                throw new InvalidDataException("Expected first item before cancellation.");
            values.Add(stream.Current);
        }
        else
        {
            hub.SendAndForget("void-" + value, ct);
            await hub.Send("task-" + value, ct);
        }

        return Results.Json(new { Process = Environment.ProcessId, User = auth.UserId.Value, Session = auth.SessionId.Value, Values = values });
    }
    catch (RemoteException ex) when (mode == "missing")
    {
        return Results.Conflict(new { Error = ex.Message });
    }

    async IAsyncEnumerable<string> Input()
    {
        yield return value;
        await Task.Yield();
        yield return new string('y', 300_000);
        yield return "finished";
    }
});
await BackplaneTestSetup.StartAsync(app);
await app.WaitForShutdownAsync();
