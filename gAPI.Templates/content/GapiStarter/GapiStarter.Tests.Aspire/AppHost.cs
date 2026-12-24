using System.Reflection;
using Aspire.Hosting.ApplicationModel;

var builder = DistributedApplication.CreateBuilder(args);
var configuration = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Debug";
#if hasFabric
var fabric = AddBuiltProject("fabric", "GapiStarter.Fabric")
    .WithEnvironment("FabricListenAddress", "127.0.0.1")
    .WithEnvironment("Port", "19757")
    .WithEnvironment("BusPort", "19758")
    .WithHttpHealthCheck("/health");
#endif
var storage = AddBuiltProject("storage", "GapiStarter.Storage.Api")
    .WithEnvironment("ConnectionStrings__DefaultConnection", "Data Source=storage-tests.db")
    .WithHttpHealthCheck("/health");
var api = AddBuiltProject("api", "GapiStarter.Api")
    .WithEnvironment("FrontendUrl", "http://localhost:19759")
    .WithEnvironment("UseMemoryDatabase", "true")
    .WithEnvironment("InitializeDatabase", "true")
    .WithEnvironment("ConnectionStrings__DefaultConnection", "GapiStarter-Tests")
    .WithHttpHealthCheck("/health");
#if busFabric
storage.WithEnvironment("ConnectionStrings__ServiceBusConnection", "Provider=Fabric;Server=127.0.0.1;Port=19758;").WaitFor(fabric);
api.WithEnvironment("ConnectionStrings__ServiceBusConnection", "Provider=Fabric;Server=127.0.0.1;Port=19758;").WaitFor(fabric);
#endif
#if backplaneFabric
api.WithEnvironment("ConnectionStrings__BackplaneConnection", "Provider=Fabric;Server=127.0.0.1;Port=19757;").WaitFor(fabric);
#endif
#if hasBus
var weather = AddBuiltProject("weather", "GapiStarter.Microservice.Weather", false);
#if busFabric
weather.WithEnvironment("ConnectionStrings__ServiceBusConnection", "Provider=Fabric;Server=127.0.0.1;Port=19758;").WaitFor(fabric);
#endif
api.WaitFor(weather);
#endif
builder.Build().Run();

// The solution build already compiles the referenced projects. Aspire starts
// those exact executables as separate resources, without a second build.
IResourceBuilder<ExecutableResource> AddBuiltProject(string name, string projectName, bool http = true)
{
    var directory = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", projectName));
    var project = Path.Combine(directory, projectName + ".csproj");
    var resource = builder.AddExecutable(name, "dotnet", directory,
        "run", "--project", project, "--configuration", configuration, "--no-build", "--no-launch-profile")
        .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
        .WithEnvironment("DOTNET_ENVIRONMENT", "Development");
    if (http)
    {
        resource.WithHttpEndpoint(name: "http");
        resource.WithEnvironment("ASPNETCORE_URLS",
            ReferenceExpression.Create($"http://127.0.0.1:{resource.GetEndpoint("http").Property(EndpointProperty.TargetPort)}"));
    }
    return resource;
}