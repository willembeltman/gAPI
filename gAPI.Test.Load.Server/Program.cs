using gAPI.Core.Server.Entities;
using gAPI.Generated;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Security.Cryptography;
using System.Text;

var builder = WebApplication.CreateBuilder(args);
var keyText = builder.Configuration["LoadTest:RunId"];
if (!Guid.TryParseExact(keyText, "N", out var key) || key == Guid.Empty)
    throw new InvalidOperationException("Set a nonempty random LoadTest__RunId.");
var useMemory = builder.Configuration.GetValue<bool>("UseMemoryDatabase");
var usePostgres = builder.Configuration.GetValue<bool>("LoadTest:PostgresRegistration");
if (useMemory == usePostgres)
    throw new InvalidOperationException("Select exactly one test database mode.");

var connection = "LoadTestMemory"; // A non-null name selects database-backed authentication.
if (usePostgres)
{
    var password = builder.Configuration["LoadTest:DatabasePassword"];
    if (string.IsNullOrWhiteSpace(password))
        throw new InvalidOperationException("Set a disposable registration database password.");
    // Do not accept an arbitrary connection string or initialize an existing app database.
    connection = new NpgsqlConnectionStringBuilder
    {
        Host = "registration-db",
        Database = "gapi_registration_test",
        Username = "gapi_registration_test",
        Password = password,
        MaxPoolSize = 128
    }.ConnectionString;
}

builder.Services.AddAutoBus(builder.Configuration);
builder.Services.AddAutoWssServer(builder.Configuration);
builder.Services.AddAutoAuthServer(useMemoryDatabase: useMemory, dbConnectionString: connection,
    registerMaxAttempt: 25_000);
var app = builder.Build();

if (usePostgres)
{
    await using var scope = app.Services.CreateAsyncScope();
    var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AuthenticationDbContext<AuthUser>>>();
    await using var database = await factory.CreateDbContextAsync();
    if (!database.Database.IsNpgsql())
        throw new InvalidOperationException("The registration test requires PostgreSQL.");
    await database.Database.EnsureCreatedAsync();
}

// This test-only handshake runs before gAPI auth; it gives no access to the regular endpoints.
MapProof("/_gapi_load/proof", postgresRegistration: false);
if (usePostgres)
    MapProof("/_gapi_load/postgres-proof", postgresRegistration: true);

app.MapAutoWssServer();
app.MapAutoAuthServer();
app.Run();

void MapProof(string address, bool postgresRegistration) => app.Map(address, proof => proof.Run(async context =>
{
    var path = context.Request.Path.Value;
    if (!HttpMethods.IsGet(context.Request.Method) || path is not { Length: 33 } ||
        !Guid.TryParseExact(path.AsSpan(1), "N", out var nonce))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    var message = postgresRegistration
        ? Encoding.ASCII.GetBytes("postgres-registration-v1:" + nonce.ToString("N"))
        : nonce.ToByteArray();
    var signature = Convert.ToHexString(HMACSHA256.HashData(key.ToByteArray(), message));
    context.Response.ContentType = "text/plain";
    await context.Response.WriteAsync(signature, context.RequestAborted);
}));
