using GapiStarter.Shared.Public.Dtos;

namespace GapiStarter.Api.Weather;

public class WeatherService
{
    public WeatherDto GetWeather(string city) => new(city, 21, "Sunny");
}
