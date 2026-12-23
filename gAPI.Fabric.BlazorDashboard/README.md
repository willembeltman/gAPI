# gAPI Fabric Blazor Dashboard

Standalone, source-distributed Fabric host. It references the gAPI.Fabric.Server NuGet package.
Run `dotnet run --project gAPI.Fabric.BlazorDashboard` from the repository root.
Configure the Fabric Port/BusPort in appsettings.json, and keep the dashboard and broker on a trusted network. Do not publish the unauthenticated diagnostics dashboard to the internet.
This application is not a NuGet package.