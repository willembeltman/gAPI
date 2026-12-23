# GapiStarter

Example gAPI application using NuGet packages 0.1.1-beta.
Run `dotnet dev-certs https --trust` for local HTTPS. The default development configuration uses local in-memory auth; configure your own database and secrets before production. Storage uses SQLite.
Start the generated Aspire AppHost, or run the API, Storage API, Fabric (when selected), Weather microservice (when selected), and chosen frontend in separate terminals. The Weather page uses the generated client. With AutoBus, the Weather microservice returns a private DTO and the API converts it into the public DTO.
For RabbitMQ and Redis start a local broker on the configured port; for Azure Service Bus set your own connection strings via environment variables or user secrets. Do not put credentials in source control. Configure both backplane and AutoBus independently. Use a unique cluster / queue name per independent deployment.
Run `dotnet test --filter "TestCategory!=Integration"` for local tests, and `dotnet test --filter "TestCategory=Integration"` to run the Aspire integration test. Install the matching MAUI workload if you chose MAUI. Aspire tests use isolated Fabric ports.


Fabric dashboard: set UseConsoleDashboard to true in the Fabric host configuration to enable console diagnostics. Keep broker and diagnostics on a trusted network.
