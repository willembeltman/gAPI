# AutoBus end-to-end tests

Three interchangeable providers, with standalone server and client executables and identical shared contracts/test logic. The server and client register their bus services normally via `IHostedBusService` and gAPI's generated `AddAutoBus`. No server runs in the client's process.

- `Shared`: the actual Example Shared.BusPrivate project, plus observable test results and callback contracts.
- `Fabric`, `RabbitMQ`, `AzureServiceBus`: separate Server and Client projects; Fabric also includes a standalone Fabric host. Each references only its own provider.
- `Server/BusService.cs` and `Client/BusTests.cs`: shared source visible in each provider project, so every provider exercises the same methods.

Start a dedicated broker for RabbitMQ (port 25672) or the official Azure Service Bus emulator (ports 5672 and 5300), then run from the repository root:

```powershell
.\Tests\AutoBus\RunTests.ps1 -Provider Fabric
.\Tests\AutoBus\RunTests.ps1 -Provider RabbitMQ
.\Tests\AutoBus\RunTests.ps1 -Provider AzureServiceBus
```

The script starts real processes, waits for a hosted subscription, runs the client, checks the exit code and stops only the processes it started. You can also launch the server and client projects directly in Visual Studio (Fabric must run first for the Fabric provider). All connections use local test endpoints by default. Configuration is per project.
