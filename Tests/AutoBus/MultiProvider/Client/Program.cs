using gAPI.Core.Server.Config;
using gAPI.Core.Server.Fabric;
using gAPI.Core.Ids;
using gAPI.Generated;
using gAPI.Test.AutoBus.Client;
using Microsoft.Extensions.DependencyInjection;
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

using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
var ct = timeout.Token;
await app.StartAsync(ct);
await app.Services.GetRequiredService<ClientBus>().Ready.Task.WaitAsync(ct);
try
{
    var context = app.Services.GetRequiredService<IBusContext>();
    switch (builder.Configuration["PersistentTest"])
    {
        case "reject":
            try
            {
                await context.TestPersistentBus.ToAny().Deliver("must-not-be-published", ct);
            }
            catch (NotSupportedException)
            {
                Console.WriteLine("UNSUPPORTED REDIS PERSISTENCE REJECTED");
                return;
            }
            throw new InvalidOperationException("Redis accepted persistence without verified durable configuration.");
        case "multi":
            var ids = new HashSet<BusConnectionId>();
            for (var i = 0; i < 80 && ids.Count < 2; i++)
                ids.Add(await context.TestBusMetadata.ToAny().GetConnection(ct));
            if (ids.Count != 2) throw new InvalidOperationException("Expected two independent server processes.");
            foreach (var id in ids)
                await context.WssBus.ToBusConnection(id).Send("before", ct);
            await context.WssBus.ToAny().Send("one", ct);
            var results = await Task.WhenAll(ids.Select(id => context.TestBusMetadata.ToBusConnection(id).GetReceived(ct)));
            if (results.Count(value => value == "one") != 1 || results.Count(value => value == "before") != 1)
                throw new InvalidOperationException("ToAny did not select exactly one server.");
            context.WssBus.ToAll().Pong("all");
            for (var i = 0; i < 20; i++)
            {
                results = await Task.WhenAll(ids.Select(id => context.TestBusMetadata.ToBusConnection(id).GetReceived(ct)));
                if (results.All(value => value == "all"))
                {
                    Console.WriteLine("REDIS MULTI-HOST TOANY/TOALL PASSED");
                    return;
                }
                await Task.Delay(100, ct);
            }
            throw new InvalidOperationException("ToAll did not reach both servers.");
        case { } mode:
            await BusTests.RunPersistentAsync(context, mode, ct);
            break;
        default:
            await BusTests.RunAsync(context, ct);
            break;
    }
}
finally { await app.StopAsync(); }
