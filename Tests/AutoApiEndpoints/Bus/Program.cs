using gAPI.Generated;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddAutoBus(builder.Configuration);
var app = builder.Build();
await app.RunAsync();
