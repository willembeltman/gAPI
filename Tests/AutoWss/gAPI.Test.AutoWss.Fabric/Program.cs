using gAPI.Fabric.Server.Extensions;
var builder = WebApplication.CreateBuilder(args);
builder.AddFabric(name: "AutoWss endpoint test", useConsoleDashboard: false);
var app = builder.Build();
app.MapGet("/test/health", () => "ready");
await app.RunAsync();
