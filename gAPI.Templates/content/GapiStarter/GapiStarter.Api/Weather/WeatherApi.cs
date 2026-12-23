using GapiStarter.Shared.Public.Dtos;
using GapiStarter.Shared.Public.Interfaces;
#if hasBus
using gAPI.Generated;
#endif

namespace GapiStarter.Api.Weather;

#if hasBus
public class WeatherApi(IBusContext busContext) : IWeatherApi
{
    public async Task<WeatherDto> GetWeather(string city, CancellationToken ct)
    {
        var result = await busContext.WeatherBus.ToAny().GetWeather(city, ct);
        return new WeatherDto(result.City, result.TemperatureC, result.Summary);
    }
}
#else
public class WeatherApi(WeatherService service) : IWeatherApi
{
    public Task<WeatherDto> GetWeather(string city, CancellationToken ct)
        => Task.FromResult(service.GetWeather(city));
}
#endif
