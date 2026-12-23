using Microsoft.Extensions.DependencyInjection;
using gAPI.Core.Server.Config;
using gAPI.Core.Server.Fabric;
using gAPI.Generated;
using Microsoft.Extensions.Hosting;
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddAutoBus(builder.Configuration);
using var app = builder.Build();
var config = app.Services.GetRequiredService<ServiceBusConfig>();
var connection = app.Services.GetRequiredService<IBusConnection>();
var expected = config.ServiceBusProvider switch
{
    "Fabric" => "FabricBaseBusConnection",
    "RabbitMQ" => "RabbitMQBaseBusConnection",
    "AzureServiceBus" => "AzureBaseBusConnection",
    "Redis" => "RedisBaseBusConnection",
    _ => throw new InvalidOperationException("Provider was not normalized.")
};
if (connection.GetType().BaseType?.Name != expected)
    throw new InvalidOperationException("Unexpected AutoBus provider.");
if (config.ServiceBusProvider != "Fabric" && app.Services.GetService<BusFabricClient>() is not null)
    throw new InvalidOperationException("Unselected Fabric client was registered.");
Console.WriteLine("AUTOBUS PROVIDER: " + config.ServiceBusProvider);

await app.RunAsync();
