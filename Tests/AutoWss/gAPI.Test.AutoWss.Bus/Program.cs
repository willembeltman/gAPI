using gAPI.Generated;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddAutoBus(builder.Configuration);
await builder.Build().RunAsync();
