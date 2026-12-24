using gAPI.Core.Client.Extensions;
using GapiStarter.App.Razor;
using gAPI.Generated;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");
var clientConfig = builder.Configuration.CreateClientConfig();
builder.Services.AddAutoAuthClient(clientConfig);
#if isApi
builder.Services.AddAutoApiClient(clientConfig);
#else
builder.Services.AddAutoWssClient(clientConfig);
#endif
await builder.Build().RunAsync();

