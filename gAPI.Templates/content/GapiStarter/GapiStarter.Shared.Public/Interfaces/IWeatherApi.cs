using gAPI.Core.Attributes;
using GapiStarter.Shared.Public.Dtos;

namespace GapiStarter.Shared.Public.Interfaces;

[GenerateApi]
#if auth
[IsAuthorized]
#endif
public interface IWeatherApi
{
    Task<WeatherDto> GetWeather(string city, CancellationToken ct);
}
