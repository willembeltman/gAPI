using gAPI.Generated;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddAutoBus(builder.Configuration);
using var host = builder.Build();
await host.RunAsync();
