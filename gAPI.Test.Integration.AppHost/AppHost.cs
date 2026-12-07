var builder = DistributedApplication.CreateBuilder(args);

builder.AddProject<Projects.gAPI_Example_Fabric>("backbus")
    .WithEnvironment("Port", "30494")
    .WithEnvironment("BusPort", "30696");

builder.Build().Run();
