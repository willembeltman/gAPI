# GapiStarter

A starting point for a complete gAPI application using NuGet packages 0.1.2-beta. It contains the usual separate API, Shared, Storage, optional application frontends and bus hosts, plus the data layer and CRUD generator projects.

## Run locally

Run `dotnet dev-certs https --trust` for local HTTPS. Start the generated Aspire AppHost (if selected). It provisions PostgreSQL using Docker, gives the API its database connection string and starts the other selected application hosts. Alternatively run the application hosts separately and configure a PostgreSQL connection string through user secrets or the environment variable `ConnectionStrings__DefaultConnection` on the API. Never commit a real database password. The API sets `InitializeDatabase=true` in Development and false in the base configuration. Set it explicitly to true to create the starter database schema on a fresh instance. This uses EF Core EnsureCreated, which is intended for the starter/demo database. For a long-lived application, adopt EF Core migrations before creating the production database and disable InitializeDatabase; do not apply an initial migration directly to an already EnsureCreated database. Storage.Api uses its own SQLite database.

For RabbitMQ and Redis start a local broker on the configured port; for Azure Service Bus set your own connection strings via environment variables or user secrets. Configure both backplane and AutoBus independently. Use a unique cluster / queue name per independent deployment.

## Configuration

Every application host has a base `appsettings.json` and a Development override. The API configuration includes database, selected service bus and backplane connection strings, and binary buffer sizes. Aspire injects the development connections; replace example addresses and credentials or override them through environment variables for your deployment.

The WebAssembly frontend reads configuration from `wwwroot`; the MAUI frontend reads the bundled files from `Resources/Raw` (including the Development override in debug builds). Both register the selected API client and authentication client directly in their startup code and load their buffer sizes and endpoints using `CreateClientConfig()`.

## CRUD code generation

The API data layer contains an ApplicationDbContext, a User entity for authentication and a small WeatherStation example entity. The generated Shared.Public DTO and interface, backend service, and (if selected) Razor CRUD pages are included so the solution builds immediately.

After changing entities or schema, run the real gAPI generators from the solution root:

```powershell
dotnet run --project GapiStarter.Generators.Backend
```

<!--#if (hasFrontend) -->
```powershell
dotnet run --project GapiStarter.Generators.Frontend
```
<!--#endif -->

Build the solution after generation. The original Weather example uses the generated client. With AutoBus, the Weather microservice returns a private DTO and the API converts it into the public DTO.

## Tests

Run `dotnet test --filter "TestCategory!=Integration"` for local tests, and `dotnet test --filter "TestCategory=Integration"` for the Aspire integration test. The tests explicitly use an isolated in-memory application database, independently of the PostgreSQL data used during development. Install the matching MAUI workload if you chose MAUI. Aspire tests use isolated Fabric ports.

<!--#if (hasDocker) -->
## Docker

Build local container images from the solution root with Docker available:

```powershell
./Docker/Build-Images.ps1
```

This builds only the selected deployable hosts; MAUI remains a native app. Configure PostgreSQL, storage and selected broker connection strings through environment variables, use persistent volumes for application data, and place the hosts on a private container network. Publishing images requires an explicit registry and `-Push`. No containers are started automatically.
<!--#endif -->

<!--#if (kubernetes) -->
## Kubernetes

See [Kubernetes/README.md](Kubernetes/README.md) for building images, setting Secrets and preparing the manifests for Kubernetes. Deployment is separate from Aspire.
<!--#endif -->

Fabric dashboard: set UseConsoleDashboard to true in the Fabric host configuration to enable console diagnostics. Keep broker and diagnostics on a trusted network.
