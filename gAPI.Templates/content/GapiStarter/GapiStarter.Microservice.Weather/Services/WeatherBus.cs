using gAPI.Core.Ids;
using gAPI.Core.Server.Interfaces;
using GapiStarter.Shared.Private.Dtos;
using GapiStarter.Shared.Private.Interfaces;

namespace GapiStarter.Microservice.Weather.Services;

public class WeatherBus : IWeatherBus, IHostedBusService
{
    public Task<SecretWeatherDto> GetWeather(string city, CancellationToken ct)
        => Task.FromResult(new SecretWeatherDto(city, 21, "Sunny", "Internal weather station"));
    public Task OnStartedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnStoppedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnSubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct) => Task.CompletedTask;
    public Task OnUnsubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct) => Task.CompletedTask;
}
