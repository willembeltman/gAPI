using gAPI.Fabric.Server.Extensions;
var builder = WebApplication.CreateBuilder(args);
builder.AddFabric(useConsoleDashboard: false, name: "AutoBus test Fabric");
var app = builder.Build();
app.Run();
