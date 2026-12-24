using Aspire.Hosting.Testing;
using gAPI.Core.Client.Config;
using gAPI.Core.Interfaces;
using gAPI.Generated;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using GapiStarter.Shared.Public.Dtos;
using GapiStarter.Shared.Public.Interfaces;
using GapiStarter.Shared.Public.Interfaces.Data;

namespace GapiStarter.Tests;

[TestClass]
public class WeatherIntegrationTests
{
    [TestMethod]
    [TestCategory("Integration")]
    public async Task WeatherAndCrudAreAvailableThroughGeneratedClient()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var appHost = await DistributedApplicationTestingBuilder.CreateAsync<Projects.GapiStarter_Tests_Aspire>(ct);
        await using var app = await appHost.BuildAsync(ct);
        await app.StartAsync(ct);
        await app.ResourceNotifications.WaitForResourceHealthyAsync("api", ct);
        var endpoint = app.GetEndpoint("api", "http");
        var config = new ClientConfig(endpoint.ToString(), "ws://" + endpoint.Authority);

#if auth
        // Require authentication before exercising Weather in this variant.
#else
        // Weather is public in this variant; exercise it before registering.
        using (var anonymousClient = CreateClient(config))
        {
            await anonymousClient.StartAsync(ct);
            try
            {
                await WaitForClientAsync(anonymousClient, ct);
                await CheckWeatherAsync(anonymousClient, ct);
            }
            finally { await anonymousClient.StopAsync(); }
        }
#endif

        // Station CRUD remains a signed-in shared catalogue in both variants.
        using var client = CreateClient(config);
        var name = Guid.NewGuid().ToString("N");
        var account = client.Services.GetRequiredService<IAccountServiceApi>();
        var registration = await account.RegisterAsync(name, name + "@example.test", "Local-example-only!42", "Local-example-only!42", ct);
        Assert.IsTrue(registration.Success, registration.Error?.ToString());

        await client.StartAsync(ct);
        try
        {
            await WaitForClientAsync(client, ct);
#if auth
            await CheckWeatherAsync(client, ct);
#endif
            var stations = client.Services.GetRequiredService<IWeatherStationsApi>();
            var created = await stations.Create(new WeatherStation { Name = "Station " + name, City = "Amsterdam" }, ct);
            Assert.IsTrue(created.Success, created.Error?.ToString());
            var station = created.Response!;
            Assert.IsNotNull(station);
            Assert.IsTrue(station.Id > 0);
            try
            {
                var read = await stations.Read(station.Id, ct);
                Assert.IsTrue(read.Success, read.Error?.ToString());
                Assert.AreEqual("Amsterdam", read.Response!.City);

                station.City = "Rotterdam";
                var updated = await stations.Update(station, ct);
                Assert.IsTrue(updated.Success, updated.Error?.ToString());
                Assert.AreEqual("Rotterdam", updated.Response!.City);

                var list = await stations.List(null, null, null, ct);
                Assert.IsTrue(list.Success, list.Error?.ToString());
                Assert.IsTrue(list.Response!.Any(item => item.Id == station.Id && item.City == "Rotterdam"));
            }
            finally
            {
                var deleted = await stations.Delete(station.Id, ct);
                Assert.IsTrue(deleted.Success, deleted.Error?.ToString());
                Assert.IsTrue(deleted.Response);
            }

            var missing = await stations.Read(station.Id, ct);
            Assert.IsFalse(missing.Success);
        }
        finally { await client.StopAsync(); }
    }

    private static IHost CreateClient(ClientConfig config)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddAutoAuthClient(config);
#if isApi
        builder.Services.AddAutoApiClient(config);
#else
        builder.Services.AddAutoWssClient(config);
#endif
        return builder.Build();
    }

    private static async Task WaitForClientAsync(IHost client, CancellationToken ct)
    {
#if isWss
        await client.Services.GetRequiredService<gAPI.Core.Client.Interfaces.IWssClientConnection>().WaitForConnectionAsync(ct);
#else
        await Task.CompletedTask;
#endif
    }

    private static async Task CheckWeatherAsync(IHost client, CancellationToken ct)
    {
        var weather = await client.Services.GetRequiredService<IWeatherApi>().GetWeather("Amsterdam", ct);
        Assert.AreEqual("Amsterdam", weather.City);
        Assert.AreEqual(21, weather.TemperatureC);
    }
}
