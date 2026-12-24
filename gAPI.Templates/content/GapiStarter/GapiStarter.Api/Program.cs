using gAPI.Generated;
using GapiStarter.Api.Weather;
using GapiStarter.Api.Data.Entities;
using GapiStarter.Api.Data.Extensions;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
#if hasBus
builder.Services.AddAutoBus(builder.Configuration);
#endif
#if isApi
builder.Services.AddAutoApiServer(builder.Configuration);
#else
builder.Services.AddAutoWssServer(builder.Configuration);
#endif
var useMemoryDatabase = builder.Configuration.GetValue<bool>("UseMemoryDatabase");
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString) ||
    (!useMemoryDatabase && !connectionString.StartsWith("Host=", StringComparison.OrdinalIgnoreCase)))
    throw new InvalidOperationException("Set ConnectionStrings:DefaultConnection to a PostgreSQL connection string beginning with Host= (or explicitly opt into UseMemoryDatabase for tests).");
builder.Services.AddAutoAuthServer(builder.Configuration);
builder.Services.AddCrudMappings();
builder.Services.AddCrudUseCases();
builder.Services.AddSingleton<WeatherService>();
var app = builder.Build();
if (useMemoryDatabase || app.Configuration.GetValue<bool>("InitializeDatabase"))
{
    await using var scope = app.Services.CreateAsyncScope();
    var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
    await using var db = await factory.CreateDbContextAsync();
    await db.Database.EnsureCreatedAsync();
}
app.Map("/health", branch => branch.Run(context => context.Response.WriteAsync("ready")));
#if isApi
app.MapAutoApiServer();
#else
app.MapAutoWssServer();
#endif
app.MapAutoAuthServer();

app.Run();
