using gAPI.Generated;

var builder = WebApplication.CreateBuilder(args);
#if USE_WSS
builder.Services.AddAutoWssServer(builder.Configuration);
#else
builder.Services.AddAutoApiServer(builder.Configuration);
#endif
builder.Services.AddAutoAuthServer(builder.Configuration);
var app = builder.Build();
app.Map("/health", branch => branch.Run(context => context.Response.WriteAsync("ready")));
#if USE_WSS
app.MapAutoWssServer();
#else
app.MapAutoApiServer();
#endif
app.MapAutoAuthServer();
app.Run();
