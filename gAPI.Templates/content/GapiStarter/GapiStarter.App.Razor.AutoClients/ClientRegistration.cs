using gAPI.Core.Client.Config;
using gAPI.Generated;
using Microsoft.Extensions.DependencyInjection;

namespace GapiStarter.App.Razor.AutoClients;

public static class ClientRegistration
{
    public static IServiceCollection AddWeatherClient(this IServiceCollection services, ClientConfig config)
    {
        services.AddAutoAuthClient(config);
#if isApi
        services.AddAutoApiClient(config);
#else
        services.AddAutoWssClient(config);
#endif
        return services;
    }
}
