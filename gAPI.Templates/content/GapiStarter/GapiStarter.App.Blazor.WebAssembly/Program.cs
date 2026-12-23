using gAPI.Core.Client.Config;
using GapiStarter.App.Razor;
using GapiStarter.App.Razor.AutoClients;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");
builder.Services.AddWeatherClient(new ClientConfig(
    builder.Configuration["ApiBackendUrl"] ?? throw new InvalidOperationException("ApiBackendUrl missing"),
    builder.Configuration["WssBackendUrl"]));
await builder.Build().RunAsync();
