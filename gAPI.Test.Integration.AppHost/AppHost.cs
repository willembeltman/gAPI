var builder = DistributedApplication.CreateBuilder(args);

var fabric = builder.AddProject<Projects.gAPI_Example_Fabric>("backbus")
    .WithEnvironment("Port", "30494")
    .WithEnvironment("BusPort", "30696");

builder.AddProject<Projects.gAPI_Example_WssServer>("wssserver", launchProfileName: "http")
    .WaitFor(fabric)
    .WithEnvironment("UseMemoryDatabase", "true")
    .WithEnvironment("ConnectionStrings__FabricConnection", "Server=localhost;Port=30494")
    .WithEnvironment("ConnectionStrings__ServiceBus", "Server=localhost;Port=30696");

builder.AddProject<Projects.gAPI_Example_ApiServer>("apiserver", launchProfileName: "http")
    .WaitFor(fabric)
    .WithEnvironment("UseMemoryDatabase", "true")
    .WithEnvironment("ConnectionStrings__FabricConnection", "Server=localhost;Port=30494")
    .WithEnvironment("ConnectionStrings__ServiceBus", "Server=localhost;Port=30696");

builder.Build().Run();
