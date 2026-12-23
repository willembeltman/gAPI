using gAPI.Core.Client.Config;
using gAPI.Core.Client.Interfaces;
using gAPI.Core.Client.Navigation;
using GapiStarter.App.Razor.AutoClients;
using Microsoft.Extensions.Configuration;

namespace GapiStarter.App.Blazor.Maui;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();
        builder.Services.AddMauiBlazorWebView();
        using var stream = FileSystem.OpenAppPackageFileAsync("appsettings.json").GetAwaiter().GetResult();
        builder.Configuration.AddJsonStream(stream);
        builder.Services.AddSingleton<IUriNavigationManager, StaticNavigationManager>();
        builder.Services.AddWeatherClient(new ClientConfig(
            builder.Configuration["ApiBackendUrl"]!,
            builder.Configuration["WssBackendUrl"]));
        return builder.Build();
    }
}