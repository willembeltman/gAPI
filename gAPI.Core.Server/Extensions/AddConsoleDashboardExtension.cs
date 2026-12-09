using gAPI.Core.Server.Config;
using gAPI.Core.Server.Dashboard;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace gAPI.Core.Server.Extensions;

public static class AddConsoleDashboardExtension
{
    public static IServiceCollection AddConsoleDashboard(this IServiceCollection services, IConfigurationManager configuration, string name)
    {
        var serverConfig = configuration.CreateServerConfig();
        return services.AddConsoleDashboard(serverConfig, name);
    }
    public static IServiceCollection AddConsoleDashboard(this IServiceCollection services, ServerConfig serverConfig, string name)
    {
        var nameGetter = new ApplicationNameGetter(name);
        services.AddSingleton(nameGetter);
        var consoleBuffer = new ConsoleBuffer();
        services.AddSingleton(consoleBuffer);
        if (CanRenderConsole())
            services.AddHostedService<DashboardConsoleOutput>();
        else
            services.AddHostedService<NormalConsoleOutput>();
        services.AddSingleton<IDashboardName>(sp => serverConfig);
        services.AddSingleton<IDashboardSnapshotGetter, DashboardSnapshotGetter>();

        return services;
    }
    private static bool CanRenderConsole()
    {
        try
        {
            return !Console.IsOutputRedirected && Console.WindowWidth >= 10;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
