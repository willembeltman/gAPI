var builder = DistributedApplication.CreateBuilder(args);
var runId = builder.Configuration["LoadTestRunId"];
if (!Guid.TryParseExact(runId, "N", out var key) || key == Guid.Empty)
    throw new InvalidOperationException("Start the Aspire stack from gAPI.Test.Load.");
var fabricPort = builder.Configuration["LoadTestFabricPort"]!;
var busPort = builder.Configuration["LoadTestBusPort"]!;
var busAddress = $"Server=127.0.0.1;Port={busPort}";
var fabric = builder.AddProject<Projects.gAPI_Example_Fabric>("backbus")
    .WithEnvironment("Port", fabricPort)
    .WithEnvironment("BusPort", busPort)
    .WithEnvironment("FabricListenAddress", "127.0.0.1")
    .WithEnvironment("Logging__LogLevel__gAPI", "Warning");
var worker = builder.AddProject<Projects.gAPI_Test_Load_Worker>("loadworker")
    .WaitFor(fabric)
    .WithEnvironment("LoadTest__RunId", runId)
    .WithEnvironment("ConnectionStrings__ServiceBusConnection", busAddress)
    .WithEnvironment("ConnectionStrings__ServiceBus", busAddress)
    .WithEnvironment("Logging__LogLevel__gAPI", "Warning");
builder.AddProject<Projects.gAPI_Test_Load_Server>("wssserver", launchProfileName: "http")
    .WaitFor(worker)
    .WithEnvironment("LoadTest__RunId", runId)
    .WithEnvironment("UseMemoryDatabase", "true")
    .WithEnvironment("ConnectionStrings__FabricConnection", $"Server=127.0.0.1;Port={fabricPort}")
    .WithEnvironment("ConnectionStrings__ServiceBusConnection", busAddress)
    .WithEnvironment("ConnectionStrings__ServiceBus", busAddress)
    .WithEnvironment("QuietPrematureWebSocketClose", "true")
    .WithEnvironment("Logging__LogLevel__Default", "Warning");
builder.Build().Run();
