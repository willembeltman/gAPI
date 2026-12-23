using gAPI.Core.Server.Dashboard;
using gAPI.Fabric.Server.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace gAPI.Fabric.Server.Extensions;

public static class AddFabricExtension
{
    public static void AddFabric(this IHostApplicationBuilder builder, string name, bool useConsoleDashboard = true)
    {
        var config = builder.Configuration.CreateFabricConfig();
        builder.Services.AddSingleton(config);

        var nameGetter = new ApplicationNameGetter(name);
        builder.Services.AddSingleton(nameGetter);

        if (useConsoleDashboard && CanRenderConsole())
        {
            var consoleBuffer = new ConsoleBuffer();
            builder.Services.AddSingleton(consoleBuffer);
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(consoleBuffer);
            builder.Services.AddHostedService<DashboardConsoleOutput>();
        }

        builder.Services.AddSingleton<PersistentBusStore>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<PersistentBusStore>());
        builder.Services.AddSingleton<FabricManager>();
        builder.Services.AddHostedService<PersistentBusDeliveryService>();
        builder.Services.AddSingleton<IDashboardName>(sp => config);
        builder.Services.AddSingleton<IDashboardSnapshotGetter>(sp => sp.GetRequiredService<FabricManager>());

        // Hosted services starten
        builder.Services.AddHostedService<FabricServer>();
        builder.Services.AddHostedService<FabricBusServer>();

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
