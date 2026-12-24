using gAPI.Core.Server.Interfaces;
using GapiStarter.Api.Data.Entities;
using GapiStarter.Api.Data.Generated.Mappings;
using GapiStarter.Api.Data.UseCases;
using Microsoft.Extensions.DependencyInjection;

namespace GapiStarter.Api.Data.Extensions;

public static class AddCrudExtensions
{
    public static IServiceCollection AddCrudUseCases(this IServiceCollection services)
    {
        services.AddScoped<IUseCase<ApplicationDbContext, WeatherStation, GapiStarter.Shared.Public.Dtos.WeatherStation, int>, WeatherStationsUseCase>();
        return services;
    }

    public static IServiceCollection AddCrudMappings(this IServiceCollection services)
    {
        services.AddScoped<Mapping<ApplicationDbContext, WeatherStation, GapiStarter.Shared.Public.Dtos.WeatherStation>, WeatherStationsMapping>();
        return services;
    }
}