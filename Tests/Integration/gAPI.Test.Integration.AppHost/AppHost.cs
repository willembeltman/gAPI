using System.Reflection;
using Aspire.Hosting.ApplicationModel;

const string fabricPort = "30494";
const string busPort = "30696";
var builder = DistributedApplication.CreateBuilder(args);
var configuration = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration
    ?? throw new InvalidOperationException("The integration AppHost has no build configuration.");

var fabric = AddBuiltTestProject("backbus", "gAPI.Example.Fabric")
    .WithEnvironment("Port", fabricPort)
    .WithEnvironment("BusPort", busPort)
    .WithEnvironment("FabricListenAddress", "127.0.0.1");

AddBuiltTestProject("wssserver", "gAPI.Example.WssServer")
    .WaitFor(fabric)
    .WithEnvironment("UseMemoryDatabase", "true")
    .WithEnvironment("ConnectionStrings__FabricConnection", "Server=127.0.0.1;Port=" + fabricPort)
    .WithEnvironment("ConnectionStrings__ServiceBus", "Server=127.0.0.1;Port=" + busPort);

AddBuiltTestProject("apiserver", "gAPI.Example.ApiServer")
    .WaitFor(fabric)
    .WithEnvironment("UseMemoryDatabase", "true")
    .WithEnvironment("ConnectionStrings__FabricConnection", "Server=127.0.0.1;Port=" + fabricPort)
    .WithEnvironment("ConnectionStrings__ServiceBus", "Server=127.0.0.1;Port=" + busPort);

builder.Build().Run();

IResourceBuilder<ExecutableResource> AddBuiltTestProject(string name, string projectName)
{
    var directory = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", "..", "..", "Example", projectName));
    var project = Path.Combine(directory, projectName + ".csproj");

    // The test build already compiles these ProjectReferences. Run the same
    // configuration directly so startup isn't gated on a second coordinated build.
    var resource = builder.AddExecutable(name, "dotnet", directory,
            "run", "--project", project, "--configuration", configuration, "--no-build", "--no-launch-profile")
        .WithHttpEndpoint(name: "http")
        .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development");

    return resource.WithEnvironment("ASPNETCORE_URLS",
        ReferenceExpression.Create($"http://127.0.0.1:{resource.GetEndpoint("http").Property(EndpointProperty.TargetPort)}"));
}
