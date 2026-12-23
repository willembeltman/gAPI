using gAPI.Core.Helpers;
using gAPI.Core.Ids;
using gAPI.Core.Server.Interfaces;
using gAPI.Generated;
using gAPI.Test.AutoApiEndpoints.Server;
using gAPI.Test.Backplane;

var builder = WebApplication.CreateBuilder(args);
var provider = BackplaneTestSetup.Configure(builder);
#if WITH_BUS
builder.Services.AddAutoBus(builder.Configuration);
#endif
builder.Services.AddAutoApiServer(builder.Configuration);
builder.Services.AddAutoAuthServer(builder.Configuration);
builder.Services.AddSingleton<Cache>();

var app = builder.Build();
app.MapAutoApiServer();
app.MapAutoAuthServer();
#if WITH_BUS
BackplaneTestSetup.MapCommon(app, provider, withBus: true);
app.MapGet("/test-bus-process-id", (IBusContext bus, CancellationToken ct) => bus.ApiEndpointBus.ToAny().GetProcessId(ct)).AllowAnonymous();
#else
BackplaneTestSetup.MapCommon(app, provider);
#endif
app.MapGet("/test/backplane/route", async (string mode, string value,
    IServerAuthenticationService auth, IClientContext clients, CancellationToken ct) =>
{
    if (auth.UserId == null) return Results.Unauthorized();

    var timeOut = TimeSpan.FromSeconds(12);
    var hub = mode switch
    {
        "user" => clients.ApiHub.ToUser(auth.UserId, timeOut),
        "all" => clients.ApiHub.ToAll(timeOut),
        "missing" => clients.ApiHub.ToSession(SessionId.New(), timeOut),
        _ => clients.ApiHub.ToSession(auth.SessionId, timeOut)
    };
    var values = new List<string>();
    try
    {
        if (mode == "stream")
        {
            await foreach (var item in hub.InvokeList(value, ct)) values.Add(item);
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
});
await BackplaneTestSetup.StartAsync(app);
await app.WaitForShutdownAsync();
