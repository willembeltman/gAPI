var builder = DistributedApplication.CreateBuilder(args);

builder.AddProject<Projects.gAPI_Example_Fabric>("backplane")
    .WithEnvironment("Port", "30494")
    .WithEnvironment("PlanePort", "30696");

builder.Build().Run();
