using gAPI.Storage.Server.Extensions;
using gAPI.Storage.Server.Data;
using Microsoft.EntityFrameworkCore;
#if hasBus
using gAPI.Generated;
#endif

var builder = WebApplication.CreateBuilder(args);
#if hasBus
builder.Services.AddAutoBus(builder.Configuration);
#endif
builder.Services.AddStorageServer(builder.Configuration, options => options.UseSqlite(
    builder.Configuration.GetConnectionString("DefaultConnection") ?? "Data Source=storage.db"));
var app = builder.Build();
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await db.Database.EnsureCreatedAsync();
}
app.MapStorageServer();
app.MapGet("/health", () => Results.Ok("ready"));
app.Run();
