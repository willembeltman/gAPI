using gAPI.Generated;
using gAPI.Storage.Server.Extensions;
using gAPI.Storage.Server.Data;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

var invariantCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentCulture = invariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = invariantCulture;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddAutoBus(builder.Configuration);
builder.Services.AddStorageServer(builder.Configuration, options => options.UseSqlite("Data Source=storage.db"));

var app = builder.Build();
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await db.Database.EnsureCreatedAsync();
}
app.MapStorageServer();
app.Run();
