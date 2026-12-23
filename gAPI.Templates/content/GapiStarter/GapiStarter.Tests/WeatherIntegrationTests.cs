using Aspire.Hosting.Testing;
using gAPI.Core.Client.Config;
using gAPI.Core.Interfaces;
using gAPI.Generated;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using GapiStarter.Shared.Public.Interfaces;

namespace GapiStarter.Tests;

[TestClass]
public class WeatherIntegrationTests
{
    [TestMethod]
    [TestCategory("Integration")]
    public async Task WeatherIsAvailableThroughGeneratedClient()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var appHost = await DistributedApplicationTestingBuilder.CreateAsync<Projects.GapiStarter_Tests_Aspire>(ct);
        await using var app = await appHost.BuildAsync(ct);
        await app.StartAsync(ct);
        await app.ResourceNotifications.WaitForResourceHealthyAsync("api", ct);
        var endpoint = app.GetEndpoint("api", "http");
        var builder = Host.CreateApplicationBuilder();
        var config = new ClientConfig(endpoint.ToString(), "ws://" + endpoint.Authority);
        builder.Services.AddAutoAuthClient(config);
#if isApi
        builder.Services.AddAutoApiClient(config);
#else
        builder.Services.AddAutoWssClient(config);
#endif
        using var client = builder.Build();
#if auth
        var name = Guid.NewGuid().ToString("N");
        var account = client.Services.GetRequiredService<IAccountServiceApi>();
        var registration = await account.RegisterAsync(name, name + "@example.test", "Local-example-only!42", "Local-example-only!42", ct);
        Assert.IsTrue(registration.Success, registration.Error?.ToString());
#endif
        await client.StartAsync(ct);
        try
        {
#if isWss
            await client.Services.GetRequiredService<gAPI.Core.Client.Interfaces.IWssClientConnection>().WaitForConnectionAsync(ct);
#endif
            var weather = await client.Services.GetRequiredService<IWeatherApi>().GetWeather("Amsterdam", ct);
            Assert.AreEqual("Amsterdam", weather.City);
            Assert.AreEqual(21, weather.TemperatureC);
        }
        finally { await client.StopAsync(); }
    }
}
