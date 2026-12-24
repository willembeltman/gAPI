using gAPI.Core.Client.Extensions;
using gAPI.Core.Client.Interfaces;
using gAPI.Core.Client.Navigation;
using gAPI.Generated;
using Microsoft.Extensions.Configuration;

namespace GapiStarter.App.Blazor.Maui;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();
        builder.Services.AddMauiBlazorWebView();
        using (var stream = FileSystem.OpenAppPackageFileAsync("appsettings.json").GetAwaiter().GetResult())
            builder.Configuration.AddJsonStream(stream);
//-:cnd:noEmit
#if DEBUG
        using (var stream = FileSystem.OpenAppPackageFileAsync("appsettings.Development.json").GetAwaiter().GetResult())
            builder.Configuration.AddJsonStream(stream);
#endif
//+:cnd:noEmit
        var clientConfig = builder.Configuration.CreateClientConfig();
        builder.Services.AddAutoAuthClient(clientConfig);
#if isApi
        builder.Services.AddAutoApiClient(clientConfig);
#else
        builder.Services.AddAutoWssClient(clientConfig);
#endif
        builder.Services.AddSingleton<IUriNavigationManager, StaticNavigationManager>();
        return builder.Build();
    }
}

