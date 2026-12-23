using gAPI.Generated;
using GapiStarter.Api.Weather;

var builder = WebApplication.CreateBuilder(args);
#if hasBus
builder.Services.AddAutoBus(builder.Configuration);
#endif
#if isApi
builder.Services.AddAutoApiServer(builder.Configuration);
#else
builder.Services.AddAutoWssServer(builder.Configuration);
#endif
builder.Services.AddAutoAuthServer(builder.Configuration);
builder.Services.AddSingleton<WeatherService>();
var app = builder.Build();
app.Map("/health", branch => branch.Run(context => context.Response.WriteAsync("ready")));
#if isApi
app.MapAutoApiServer();
#else
app.MapAutoWssServer();
#endif
app.MapAutoAuthServer();

app.Run();
