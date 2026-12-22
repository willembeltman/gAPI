using System.Reflection;

var builder = DistributedApplication.CreateBuilder(args);
var configuration = Assembly.GetExecutingAssembly()
    .GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Debug";

const string fabricPort = "35494", busPort = "35696";
var fabric = AddBuilt("camera-fabric", "gAPI.Example.Fabric")
    .WithEnvironment("Port", fabricPort)
    .WithEnvironment("BusPort", busPort)
    .WithEnvironment("FabricListenAddress", "127.0.0.1");

var storage = AddBuilt("camera-storage", "gAPI.Test.CameraBus")
    .WaitFor(fabric)
    .WithEnvironment("CameraHoldSecondWrite", builder.Configuration["CameraHoldSecondWrite"] ?? "false")
    .WithEnvironment("ConnectionStrings__ServiceBusConnection", "Server=127.0.0.1;Port=" + busPort);

var api = AddBuilt("camera-api", "gAPI.Test.CameraApi")
    .WaitFor(fabric)
    .WaitFor(storage)
    .WithEnvironment("ConnectionStrings__FabricConnection", "Server=127.0.0.1;Port=" + fabricPort)
    .WithEnvironment("ConnectionStrings__ServiceBusConnection", "Server=127.0.0.1;Port=" + busPort);

var apiEndpoint = api.GetEndpoint("http");
AddBuilt("camera-client", "gAPI.Test.CameraClient")
    .WaitFor(api)
    .WithEnvironment("CameraTestMode", builder.Configuration["CameraTestMode"] ?? "cancel")
    .WithEnvironment("ApiBackendUrl", apiEndpoint)
    .WithEnvironment("WssBackendUrl", ReferenceExpression.Create($"ws://{apiEndpoint.Property(EndpointProperty.HostAndPort)}"));
builder.Build().Run();

IResourceBuilder<ExecutableResource> AddBuilt(string name, string projectName)
{
    var folder = projectName switch
    {
        "gAPI.Test.CameraApi" => "gAPI.Test.CameraApiHost",
        "gAPI.Test.CameraBus" => "gAPI.Test.LanCloudHost",
        _ => projectName
    };
    var directory = projectName == "gAPI.Example.Fabric"
        ? Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", "..", "..", "Example", folder))
        : Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", folder));
    var resource = builder
        .AddExecutable(name, "dotnet", directory, "run", "--project", Path.Combine(directory, projectName + ".csproj"), "--configuration", configuration, "--no-build", "--no-launch-profile")
        .WithHttpEndpoint(name: "http")
        .WithEnvironment("Logging__LogLevel__Default", "Warning");
    return resource
        .WithEnvironment("ASPNETCORE_URLS", ReferenceExpression.Create($"http://127.0.0.1:{resource.GetEndpoint("http").Property(EndpointProperty.TargetPort)}"));
}