using gAPI.Generated;
using gAPI.Test.CameraBus;
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<StorageState>();
builder.Services.AddAutoBus(builder.Configuration);
var app = builder.Build();
app.MapGet("/probe", (StorageState state) => new { count = state.Count });
app.MapPost("/release-second-write", (StorageState state) =>
{
    state.ReleaseSecondWrite.TrySetResult();
    return Results.NoContent();
});
await app.RunAsync();