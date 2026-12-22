using gAPI.Generated;
using gAPI.Test.CameraApi;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<ProbeState>();
builder.Services.AddAutoBus(builder.Configuration);
builder.Services.AddAutoWssServer(builder.Configuration);
builder.Services.AddAutoAuthServer(useMemoryDatabase: true, dbConnectionString: "CameraTestMemory");
var app = builder.Build();
app.Map("/probe", probe => probe.Run(async context =>
    await context.Response.WriteAsJsonAsync(context.RequestServices.GetRequiredService<ProbeState>().Snapshot())));
app.Map("/pending-move", probe => probe.Run(async context =>
    await context.Response.WriteAsJsonAsync(context.RequestServices.GetRequiredService<ProbeState>().MoveNextPending)));
app.Map("/active-cameras", route => route.Run(async context =>
{
    var state = context.RequestServices.GetRequiredService<ProbeState>();
    await context.Response.WriteAsJsonAsync(state.IsActive ? new[] { "test-camera" } : Array.Empty<string>());
}));
app.MapAutoWssServer();
app.MapAutoAuthServer();
await app.RunAsync();