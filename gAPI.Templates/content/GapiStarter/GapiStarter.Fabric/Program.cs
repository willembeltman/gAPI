using GapiStarter.Fabric;
using gAPI.Fabric.Server.Extensions;

var builder = WebApplication.CreateBuilder(args);

builder.AddFabric(useConsoleDashboard: builder.Configuration.GetValue("UseConsoleDashboard", false), name: "GapiStarter.Fabric");

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();
app.MapGet("/health", () => Results.Ok("ready"));

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
