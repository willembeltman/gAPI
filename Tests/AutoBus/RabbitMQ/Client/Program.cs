using gAPI.Generated;
using gAPI.Test.AutoBus.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddAutoBus(builder.Configuration);
using var app = builder.Build();
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
await app.StartAsync(timeout.Token);
await app.Services.GetRequiredService<ClientBus>().Ready.Task.WaitAsync(timeout.Token);
try
{
    var context = app.Services.GetRequiredService<IBusContext>();
    if (builder.Configuration["PersistentTest"] is { } mode)
        await BusTests.RunPersistentAsync(context, mode, timeout.Token);
    else
        await BusTests.RunAsync(context, timeout.Token);
}
finally { await app.StopAsync(); }
