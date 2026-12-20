using gAPI.Core.Client.Config;
using gAPI.Core.Client.Interfaces;
using gAPI.Generated;
using gAPI.Test.CameraClient;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<ClientState>();
builder.Services.AddAuthorization();
var config = new ClientConfig(builder.Configuration["ApiBackendUrl"]!, builder.Configuration["WssBackendUrl"]!);
builder.Services.AddAutoWssClient(config);
builder.Services.AddAutoAuthClient(config);

var app = builder.Build();

app.MapGet("/probe", (ClientState state, IWssClientConnection connection) => new
{
    pid = Environment.ProcessId,
    state.Frames, state.StartedAt, state.FirstAt, state.SecondAt, state.CanceledAt,
    connected = connection.IsConnected,
    state.CallError
});
app.MapPost("/stop", (HttpContext context, IHostApplicationLifetime lifetime) =>
{
    context.Response.OnCompleted(() =>
    {
        lifetime.StopApplication();
        return Task.CompletedTask;
    });
    return Results.NoContent();
});
await app.RunAsync();