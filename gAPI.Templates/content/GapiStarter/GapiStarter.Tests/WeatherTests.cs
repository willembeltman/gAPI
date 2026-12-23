#if hasBus
extern alias BusHost;
using BusHost::GapiStarter.Microservice.Weather.Services;
#else
extern alias ServerApi;
using ServerApi::GapiStarter.Api.Weather;
#endif
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GapiStarter.Tests;

[TestClass]
public class WeatherTests
{
    [TestMethod]
#if hasBus
    public async Task WeatherServiceReturnsWeatherForRequestedCity()
    {
        var weather = await new WeatherBus().GetWeather("Amsterdam", CancellationToken.None);
        Assert.AreEqual("Amsterdam", weather.City);
        Assert.AreEqual(21, weather.TemperatureC);
        Assert.AreEqual("Internal weather station", weather.InternalSource);
    }
#else
    public void WeatherServiceReturnsWeatherForRequestedCity()
    {
        var weather = new WeatherService().GetWeather("Amsterdam");
        Assert.AreEqual("Amsterdam", weather.City);
        Assert.AreEqual(21, weather.TemperatureC);
    }
#endif
}