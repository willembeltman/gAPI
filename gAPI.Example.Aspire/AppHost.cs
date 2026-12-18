var builder = DistributedApplication.CreateBuilder(args);

// OPTIE 1: Fabric (gAPI Fabric Server)
var backbus = builder.AddDotnetProject("backbus", "../gAPI.Example.Fabric/gAPI.Example.Fabric.csproj")
    .WithEnvironment("Port", "30494")
    .WithEnvironment("BusPort", "30696");

var storage = builder.AddDotnetProject("storage", "../gAPI.Example.Storage/gAPI.Example.Storage.csproj")
    .WithEnvironment("BaseUrl", "https://localhost:7275")
    .WithEnvironment("ConnectionStrings__ServiceBus", "Server=localhost;Port=30696");

var apiServer = builder.AddDotnetProject("apiserver", "../gAPI.Example.ApiServer/gAPI.Example.ApiServer.csproj")
    .WithReference(backbus)
    .WithReference(storage)
    .WaitFor(backbus)
    .WaitFor(storage)
    .WithEnvironment("FrontendUrl", "IsApp_SoNoCors")
    .WithEnvironment("UseMemoryDatabase", "true")
    .WithEnvironment("QueueName", "Standard")
    .WithEnvironment("ConnectionStrings__DefaultConnection", "UsingMemoryDatabase_SoNoConnectionstring")
    .WithEnvironment("ConnectionStrings__StorageConnection", "Provider=StorageServer;UrlTimeout=1;AuthenticateTimeout=15")
    .WithEnvironment("ConnectionStrings__FabricConnection", "Server=localhost;Port=30494")
    .WithEnvironment("ConnectionStrings__ServiceBus", "Server=localhost;Port=30696");

var apiClient = builder.AddDotnetProject("apiclient", "../gAPI.Example.ApiClient/gAPI.Example.ApiClient.csproj")
    .WithReference(apiServer)
    .WaitFor(apiServer)
    .WithEnvironment("ApiBackendUrl", "https://localhost:7048")
    .WithEnvironment("WssBackendUrl", "wss://127.0.0.1:7048");

var wssServer = builder.AddDotnetProject("wssserver", "../gAPI.Example.WssServer/gAPI.Example.WssServer.csproj")
    .WithReference(backbus)
    .WithReference(storage)
    .WaitFor(backbus)
    .WaitFor(storage)
    .WithEnvironment("FrontendUrl", "IsApp_SoNoCors")
    .WithEnvironment("UseMemoryDatabase", "true")
    .WithEnvironment("QueueName", "Standard")
    .WithEnvironment("ConnectionStrings__DefaultConnection", "UsingMemoryDatabase_SoNoConnectionstring")
    .WithEnvironment("ConnectionStrings__StorageConnection", "Provider=StorageServer;UrlTimeout=1;AuthenticateTimeout=15")
    .WithEnvironment("ConnectionStrings__FabricConnection", "Server=localhost;Port=30494")
    .WithEnvironment("ConnectionStrings__ServiceBus", "Server=localhost;Port=30696");

var wssClient = builder.AddDotnetProject("wssclient", "../gAPI.Example.WssClient/gAPI.Example.WssClient.csproj")
    .WithReference(wssServer)
    .WaitFor(wssServer)
    .WithEnvironment("ApiBackendUrl", "https://localhost:7049")
    .WithEnvironment("WssBackendUrl", "wss://127.0.0.1:7049");

var microService1 = builder.AddDotnetProject("microservice1", "../gAPI.Example.MicroService1/gAPI.Example.MicroService1.csproj")
    .WithReference(backbus)
    .WaitFor(backbus)
    .WithEnvironment("ConnectionStrings__ServiceBus", "Server=localhost;Port=30696")
    .WithEnvironment("QueueName", "Standard");

var microService2 = builder.AddDotnetProject("microservice2", "../gAPI.Example.MicroService2/gAPI.Example.Microservice2.csproj")
    .WithReference(backbus)
    .WaitFor(backbus)
    .WithEnvironment("ConnectionStrings__ServiceBus", "Server=localhost;Port=30696")
    .WithEnvironment("QueueName", "Standard");

builder.AddDotnetProject("gapi-test-storage", "../gAPI.Example.Storage/gAPI.Example.Storage.csproj");

builder.Build().Run();

//// OPTIE 2: RabbitMQ
//var rabbitMq = builder.AddRabbitMQ("ServiceBusConnection")
//                      .WithManagementPlugin();
//var mainApp = builder.AddDotnetProject("mainapp", "../gAPI.Example.MainApp/gAPI.Example.MainApp.csproj")
//    .WithReference(rabbitMq)
//    .WaitFor(rabbitMq)
//    .WithEnvironment("QueueName", "Standard");
//var microService1 = builder.AddDotnetProject("microservice1", "../gAPI.Example.MicroService1/gAPI.Example.MicroService1.csproj")
//    .WithReference(rabbitMq)
//    .WaitFor(rabbitMq)
//    .WithEnvironment("QueueName", "Standard");
//var microService2 = builder.AddDotnetProject("microservice2", "../gAPI.Example.MicroService2/gAPI.Example.Microservice2.csproj")
//    .WithReference(rabbitMq)
//    .WaitFor(rabbitMq)
//    .WithEnvironment("QueueName", "Standard");
//builder.Build().Run();


//// OPTIE 3: Azure Service Bus
//// 1. Voeg Azure Service Bus toe én dwing hem om lokaal als emulator te draaien.
//// Dit regelt de juiste Microsoft-images, poorten en SQL Server volledig automatisch!
//var AzureServiceBus = builder.AddAzureServiceBus("ServiceBusConnection")
//                             .RunAsEmulator();

//// 2. Koppel de applicaties. Aspire injecteert nu AUTOMATISCH de juiste lokale connectiestring.
//var mainApp = builder.AddDotnetProject("mainapp", "../gAPI.Example.MainApp/gAPI.Example.MainApp.csproj")
//    .WithReference(AzureServiceBus)
//    .WaitFor(AzureServiceBus)
//    .WithEnvironment("QueueName", "Standard");

//var microService1 = builder.AddDotnetProject("microservice1", "../gAPI.Example.MicroService1/gAPI.Example.MicroService1.csproj")
//    .WithReference(AzureServiceBus)
//    .WaitFor(AzureServiceBus)
//    .WithEnvironment("QueueName", "Standard");

//var microService2 = builder.AddDotnetProject("microservice2", "../gAPI.Example.MicroService2/gAPI.Example.Microservice2.csproj")
//    .WithReference(AzureServiceBus)
//    .WaitFor(AzureServiceBus)
//    .WithEnvironment("QueueName", "Standard");

//builder.Build().Run();


