# AutoBus end-to-end tests

Four interchangeable providers, with standalone server and client executables and identical shared contracts/test logic. The server and client register their bus services normally via `IHostedBusService` and gAPI's generated `AddAutoBus`. No server runs in the client's process.

- `Shared`: the actual Example Shared.BusPrivate project, plus observable test results and callback contracts.
- `Fabric`, `RabbitMQ`, `AzureServiceBus`: separate Server and Client projects; Fabric also includes a standalone Fabric host. Each references only its own provider.
- `Server/BusService.cs` and `Client/BusTests.cs`: shared source visible in each provider project, so every provider exercises the same methods.

Start a dedicated broker for RabbitMQ (port 25672) or the official Azure Service Bus emulator (ports 5672 and 5300) or Redis with durable AOF (port 26379), then run from the repository root:

```powershell
.\Tests\AutoBus\RunTests.ps1 -Provider Fabric
.\Tests\AutoBus\RunTests.ps1 -Provider RabbitMQ
.\Tests\AutoBus\RunTests.ps1 -Provider AzureServiceBus
.\Tests\AutoBus\RunTests.ps1 -Provider Redis
```

The script starts real processes, waits for a hosted subscription, runs the client, checks the exit code and stops only the processes it started. You can also launch the server and client projects directly in Visual Studio (Fabric must run first for the Fabric provider). All connections use local test endpoints by default. Configuration is per project.

## Persistent delivery (issue 54)

The existing separate Client and Server projects for each provider exercise persistent acceptance, explicit Transient override, and invalid call routes/types in addition to the original 17 checks. The Client can also run with `--PersistentTest=enqueue` before the server exists, and then `--PersistentTest=verify` after the server starts. The receiver deliberately fails the first `retry` message so the second mode checks redelivery. For Fabric, configure `PersistentBusDatabasePath` to a dedicated test database, kill Fabric between enqueue and verify, then restart using the same file. For RabbitMQ, restart the same durable broker container between modes. The Azure emulator is for local provider checks, not a proof of cloud broker disaster recovery.

To verify compile-time rejection, deliberately build the Fabric Client with `-p:DefineConstants=GAPI_TEST_INVALID_PERSISTENCE`. This should fail with the explicit AutoBus errors for void, Task<int>, and streaming arguments. Rebuild normally afterward.

For Redis (7.4+), run an isolated local broker configured for durable writes:

    docker run --name gapi-autobus-redis -d -p 127.0.0.1:26379:6379 redis:7.4-alpine redis-server --appendonly yes --appendfsync always --maxmemory-policy noeviction --no-appendfsync-on-rewrite no
    .\Tests\AutoBus\RunTests.ps1 -Provider Redis

As with RabbitMQ, run the Redis Client with --PersistentTest=enqueue without the Server, restart the same broker container, launch the Server and run the Client with --PersistentTest=verify. Run with --PersistentTest=reject against a Redis with appendonly disabled (or without CONFIG GET access) to verify explicit rejection. Run two Redis Server instances and the Redis Client with --PersistentTest=multi to verify ToAny sends to one server and ToAll reaches both. These extra modes reuse the ordinary generated contracts and separate processes.

## Runtime provider selection

The MultiProvider Server and Client reference all three external transport packages plus the built-in Fabric provider. The same binaries can select any provider using ConnectionStrings:ServiceBusConnection, e.g.:

- Provider=Fabric;Server=localhost;Port=31696;
- Provider=RabbitMQ;amqp://guest:guest@127.0.0.1:25672/
- Provider=AzureServiceBus;Endpoint=... (native Azure connection string)
- Provider=Redis;127.0.0.1:26379,allowAdmin=true

Select the same provider and broker on both independent projects. The program checks the resolved IBusConnection type and that the Fabric client is not registered when another provider is selected, then executes the same full test suite. An explicit provider name is case-insensitive; Fabric is the default. For compatibility, a project referencing only RabbitMQ or only Azure Service Bus as an external provider still infers that provider from its native AMQP URI or Endpoint= connection string; Redis uses an explicit selector.

For example, the runtime-selection test can be launched with:

    .\Tests\AutoBus\RunTests.ps1 -Provider MultiProvider -ConnectionString 'Provider=Redis;127.0.0.1:26379,allowAdmin=true'

The same built binaries are used by adding -NoBuild for subsequent broker selections.
