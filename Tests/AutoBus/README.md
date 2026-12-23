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

## Persistent delivery (issue 54)

The existing separate Client and Server projects for each provider exercise persistent acceptance, explicit Transient override, and invalid call routes/types in addition to the original 17 checks. The Client can also run with `--PersistentTest=enqueue` before the server exists, and then `--PersistentTest=verify` after the server starts. The receiver deliberately fails the first `retry` message so the second mode checks redelivery. For Fabric, configure `PersistentBusDatabasePath` to a dedicated test database, kill Fabric between enqueue and verify, then restart using the same file. For RabbitMQ, restart the same durable broker container between modes. The Azure emulator is for local provider checks, not a proof of cloud broker disaster recovery.

To verify compile-time rejection, deliberately build the Fabric Client with `-p:DefineConstants=GAPI_TEST_INVALID_PERSISTENCE`. This should fail with the explicit AutoBus errors for void, Task<int>, and streaming arguments. Rebuild normally afterward.