var builder = DistributedApplication.CreateBuilder(args);
var postgres = builder.AddPostgres("postgres").WithDataVolume();
var database = postgres.AddDatabase("database", "gapistarter");
#if hasFabric
var fabric = builder.AddDotnetProject("fabric", "../GapiStarter.Fabric/GapiStarter.Fabric.csproj")
    .WithEnvironment("Port", "18757")
    .WithEnvironment("BusPort", "18758")
    .WithHttpHealthCheck("/health");
#endif
var storage = builder.AddDotnetProject("storage", "../GapiStarter.Storage.Api/GapiStarter.Storage.Api.csproj")
    .WithEnvironment("ConnectionStrings__DefaultConnection", "Data Source=storage.db")
    .WithHttpHealthCheck("/health");
var api = builder.AddDotnetProject("api", "../GapiStarter.Api/GapiStarter.Api.csproj")
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WithEnvironment("InitializeDatabase", "true")
    .WithReference(database, connectionName: "DefaultConnection")
    .WaitFor(database)
    .WithHttpHealthCheck("/health");
#if busFabric
storage.WithEnvironment("ConnectionStrings__ServiceBusConnection", "Provider=Fabric;Server=127.0.0.1;Port=18758;").WaitFor(fabric);
api.WithEnvironment("ConnectionStrings__ServiceBusConnection", "Provider=Fabric;Server=127.0.0.1;Port=18758;").WaitFor(fabric);
#endif
#if backplaneFabric
api.WithEnvironment("ConnectionStrings__BackplaneConnection", "Provider=Fabric;Server=127.0.0.1;Port=18757;").WaitFor(fabric);
#endif
#if hasBus
var weather = builder.AddDotnetProject("weather", "../GapiStarter.Microservice.Weather/GapiStarter.Microservice.Weather.csproj");
#if busFabric
weather.WithEnvironment("ConnectionStrings__ServiceBusConnection", "Provider=Fabric;Server=127.0.0.1;Port=18758;").WaitFor(fabric);
#endif
api.WaitFor(weather);
#endif
#if wasm
builder.AddDotnetProject("frontend", "../GapiStarter.App.Blazor.WebAssembly/GapiStarter.App.Blazor.WebAssembly.csproj").WaitFor(api);
#endif
builder.Build().Run();
