using gAPI.Core.Ids;
using gAPI.Core.Server.Backplane;
using gAPI.Core.Server.Entities;
using gAPI.Core.Server.Fabric;
using gAPI.Core.Server.Interfaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace gAPI.Test.Backplane;

internal static class BackplaneTestSetup
{
    internal static string Configure(WebApplicationBuilder builder)
    {
        if (!builder.Environment.IsDevelopment())
            throw new InvalidOperationException("This is an isolated Development-only test host.");
        var urls = builder.Configuration["Urls"] ?? "";
        if (!Uri.TryCreate(urls, UriKind.Absolute, out var address) || !address.IsLoopback || address.Scheme != "http")
            throw new InvalidOperationException("The test host must listen on one explicit HTTP loopback address.");

        // Both actual backend processes share the same disposable authentication database.
        // Never allow this test to initialize an existing application database.
        var db = new NpgsqlConnectionStringBuilder(builder.Configuration.GetConnectionString("DefaultConnection"));
        if (db.Host is not ("127.0.0.1" or "localhost") || !db.Database!.StartsWith("gapi_bp_", StringComparison.Ordinal))
            throw new InvalidOperationException("Use an isolated local gapi_bp_* PostgreSQL test database.");

        var provider = builder.Configuration["Backplane:Provider"]
            ?? throw new InvalidOperationException("Choose Fabric, Redis, RabbitMQ or AzureServiceBus.");
        var connection = builder.Configuration["Backplane:Connection"];
        var cluster = builder.Configuration["Backplane:Cluster"] ?? throw new InvalidOperationException("Missing isolated cluster name.");
        if (provider is not ("Fabric" or "Redis" or "RabbitMQ" or "AzureServiceBus"))
            throw new InvalidOperationException("Unsupported backplane: " + provider);
        if (provider == "Fabric")
            connection = builder.Configuration.GetConnectionString("FabricConnection");
        ArgumentException.ThrowIfNullOrWhiteSpace(connection);

        // These are normal generated AddAutoApi/WssServer(configuration) settings,
        // not an extra test-side factory or a substitute transport.


        builder.Configuration["ConnectionStrings:BackplaneConnection"] = $"Provider={provider};Cluster={cluster};{connection}";
        builder.Configuration["ConnectionStrings:FabricConnection"] = null;
        return provider;
    }

    internal static async Task StartAsync(WebApplication app)
    {
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AuthenticationDbContext<AuthUser>>>();
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.EnsureCreatedAsync();
        }
        await app.StartAsync();
        var fabric = app.Services.GetRequiredService<FabricClient>();
        var expected = app.Configuration["Backplane:Provider"]!;
        var selected = app.Services.GetService<IBackplaneTransportFactory>();
        if (expected == "Fabric" ? selected != null : selected?.GetType().Name != expected + "BackplaneFactory")
            throw new InvalidOperationException("The selected backplane provider was not registered by the generator: " + expected);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        while (!fabric.IsConnected || fabric.FabricConnectionId.Value < 0)
            await Task.Delay(20, timeout.Token);
        Console.WriteLine("SERVER READY");
    }

    internal static void MapCommon(WebApplication app, string provider, bool withBus = false)
    {
        // Test-only diagnostic endpoints. All authenticated probes require the actual
        // generated authentication middleware (including the cookie from the client).
        app.MapGet("/test-process-id", () => Environment.ProcessId).AllowAnonymous();
        app.MapGet("/test/health", (FabricClient fabric) => fabric.IsConnected && fabric.FabricConnectionId.Value >= 0
            ? Results.Ok() : Results.StatusCode(503));
        app.MapGet("/test/topology", (FabricClient fabric) => new
        {
            Topology = provider + (withBus ? "/Bus" : "/NoBus"),
            BusProcess = withBus ? (int?)null : -1,
            ServerProcess = Environment.ProcessId,
            FabricManagerId = fabric.FabricManagerId.Value,
            FabricConnectionId = fabric.FabricConnectionId.Value
        });

        // Exercise the same one-shot cookie-cache API used by the real WSS handshake.
        // Only a random synthetic value is used, never a real authentication token.
        app.MapPost("/test/backplane/cache/{probeId}/{value}", async (string probeId, string value,
            IServerAuthenticationService auth, FabricClient fabric, CancellationToken ct) =>
        {
            if (auth.UserId == null) return Results.Unauthorized();
            await fabric.UpdateSession(new SessionId(probeId), value, ct);
            return Results.Ok();
        });
        app.MapGet("/test/backplane/cache/{probeId}", async (string probeId,
            IServerAuthenticationService auth, FabricClient fabric, CancellationToken ct) =>
        {
            if (auth.UserId == null) return Results.Unauthorized();
            return Results.Json(new { Value = await fabric.GetSessionCookieData(probeId, ct) });
        });
    }
}
