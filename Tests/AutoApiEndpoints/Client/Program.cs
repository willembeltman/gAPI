using gAPI.Core.Interfaces;
using gAPI.Generated;
using gAPI.Test.AutoApiEndpoints.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddAutoApiClient(builder.Configuration);
builder.Services.AddAutoAuthClient(builder.Configuration);
using var app = builder.Build();
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
var ct = timeout.Token;
var account = app.Services.GetRequiredService<IAccountServiceApi>();
var suffix = Guid.NewGuid().ToString("N");
const string password = "Local-example-only!42";
Console.WriteLine("Starting client host");
await app.StartAsync(ct);
Console.WriteLine("Client host started; registering account");
var registered = await account.RegisterAsync("api-" + suffix, suffix + "@example.test", password, password, ct);
Assert.True(registered.Success, registered.Error?.ToString());
Console.WriteLine("Account registered");
try
{
    var tests = new ApiTests(app.Services, builder.Configuration.GetValue<bool>("RunBusTests"), builder.Configuration.GetValue<bool>("RunWithFabric"), ct);
    await tests.RunAsync();
    Console.WriteLine("AUTOAPI ENDPOINTS: ALL TESTS PASSED");
}
finally
{
    await app.StopAsync(CancellationToken.None);
}
