using gAPI.Core.Attributes;
using GapiStarter.Shared.Private.Dtos;

namespace GapiStarter.Shared.Private.Interfaces;

[GenerateBus]
public interface IWeatherBus
{
    Task<SecretWeatherDto> GetWeather(string city, CancellationToken ct);
}
