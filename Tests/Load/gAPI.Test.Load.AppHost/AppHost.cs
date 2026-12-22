var builder = DistributedApplication.CreateBuilder(args);
var runId = builder.Configuration["LoadTestRunId"];
if (!Guid.TryParseExact(runId, "N", out var key) || key == Guid.Empty)
    throw new InvalidOperationException("Start the Aspire stack from gAPI.Test.Load.");
var fabricPort = builder.Configuration["LoadTestFabricPort"]!;
var busPort = builder.Configuration["LoadTestBusPort"]!;
var busAddress = $"Server=127.0.0.1;Port={busPort}";
var fabric = builder.AddDotnetProject("backbus", "../../../Example/gAPI.Example.Fabric/gAPI.Example.Fabric.csproj")
    .WithEnvironment("Port", fabricPort)
    .WithEnvironment("BusPort", busPort)
    .WithEnvironment("FabricListenAddress", "127.0.0.1")
    .WithEnvironment("Logging__LogLevel__gAPI", "Warning");
var worker = builder.AddDotnetProject("loadworker", "../gAPI.Test.Load.Worker/gAPI.Test.Load.Worker.csproj")
    .WaitFor(fabric)
    .WithEnvironment("LoadTest__RunId", runId)
    .WithEnvironment("ConnectionStrings__ServiceBusConnection", busAddress)
    .WithEnvironment("ConnectionStrings__ServiceBus", busAddress)
    .WithEnvironment("Logging__LogLevel__gAPI", "Warning");
var server = builder.AddDotnetProject("wssserver", "../gAPI.Test.Load.Server/gAPI.Test.Load.Server.csproj", options => options.LaunchProfileName = "http")
    .WaitFor(worker)
    .WithEnvironment("LoadTest__RunId", runId)
    .WithEnvironment("UseMemoryDatabase", builder.Configuration["LoadTestPostgresPort"] is null ? "true" : "false")
    .WithEnvironment("LoadTest__PushEnabled", builder.Configuration["LoadTestPushEnabled"] ?? "false")
    .WithEnvironment("ConnectionStrings__FabricConnection", $"Server=127.0.0.1;Port={fabricPort}")
    .WithEnvironment("ConnectionStrings__ServiceBusConnection", busAddress)
    .WithEnvironment("ConnectionStrings__ServiceBus", busAddress)
    .WithEnvironment("QuietPrematureWebSocketClose", "true")
    .WithEnvironment("Logging__LogLevel__Default", "Warning");
if (builder.Configuration["LoadTestPostgresPort"] is { } postgresPort)
{
    var password = Environment.GetEnvironmentVariable("GAPI_LOAD_DB_PASSWORD");
    if (string.IsNullOrWhiteSpace(password))
        throw new InvalidOperationException("Set GAPI_LOAD_DB_PASSWORD for the disposable PostgreSQL instance.");
    server.WithEnvironment("LoadTest__MixedWorkload", "true")
        .WithEnvironment("LoadTest__LocalPostgresPort", postgresPort)
        .WithEnvironment("LoadTest__DatabasePassword", password);
}
builder.Build().Run();
