using gAPI.Fabric.Server.Extensions;

var builder = WebApplication.CreateBuilder(args);
builder.AddFabric("gAPI.Test.AutoApiEndpoints.Fabric", useConsoleDashboard: false);
var app = builder.Build();
app.MapGet("/health", () => "ready");
app.Run();
