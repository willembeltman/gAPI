using gAPI.Generated;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
if (!Guid.TryParseExact(builder.Configuration["LoadTest:RunId"], "N", out var key) || key == Guid.Empty)
    throw new InvalidOperationException("Set a nonempty random LoadTest__RunId.");
builder.Services.AddAutoBus(builder.Configuration);
await builder.Build().RunAsync();
