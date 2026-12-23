# Real selectable backplane endpoint integration matrix

Each scenario runs actual independent executable projects:

- `Tests/AutoApiEndpoints/BackplaneServer` and `BackplaneClient` link the existing AutoAPI endpoint implementations/contracts. The cross-client uses AutoAPI/SSE and normally generated auth/client registrations.
- `Tests/AutoWss/gAPI.Test.AutoWss.BackplaneServer` and `gAPI.Test.AutoWss.BackplaneClient` reuse the existing AutoWSS endpoint implementation and contract library. HTTP authentication is intentionally directed at backend B while the WebSocket connects to backend A for the cross probe.
- Existing Shared projects and original Client programs are reused unmodified. The original clients run all their normal assertions first, then the new cross-backend test clients run independently.
- There is **no** Fabric bridge for Redis, RabbitMQ or Azure Service Bus. The new servers select their provider through the generated `AddAutoApiServer(configuration)` / `AddAutoWssServer(configuration)` registrations. The runner supplies `ConnectionStrings:BackplaneConnection` in the normal `Provider=...;Cluster=...;native connection string` form and verifies the selected transport factory.

There are four providers (Fabric, Redis, RabbitMQ, AzureServiceBus), each tested with both endpoint protocols. Start isolated local broker instances and supply their connections via environment variables (do not use production services):

```powershell
$env:GAPI_TEST_REDIS = 'localhost:26379'
$env:GAPI_TEST_RABBITMQ = 'amqp://testuser:testpassword@localhost:25672/'
$env:GAPI_TEST_AZURE_SERVICE_BUS = 'Endpoint=sb://localhost:5672;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;'
./Run.ps1
```

`Run.ps1 -Provider Redis -Protocol AutoApi` selects one scenario. Use `-SkipBuild` after compiling, or `-SkipBaseline` for diagnosing the additional cross-backend assertions alone. The local Fabric control starts its existing Fabric project; the other brokers are supplied by the caller so the runner never stops them. Use `-TraceBackplane` to capture detailed gAPI traces.

The independent provider choice is also exercised explicitly:

```powershell
./Run.ps1 -Provider Redis -Protocol AutoApi -WithFabricAutoBus
```

This starts a separately compiled `BackplaneServerWithBus` executable, the ordinary Fabric service bus host and an existing standalone AutoBus test service. The original AutoAPI client performs its complete bus relay suite (including actual process IDs and binary streaming). Realtime callbacks and cross-backend reconnection still use the chosen Redis backplane, not Fabric. Existing baseline tests remain unchanged.

Run the launcher in PowerShell 7.4 or newer. Docker must be running with a local PostgreSQL 18 image (it supplies a throwaway relational authentication DB). The runner starts its own uniquely named container, generates a unique database for each test scenario and allocates unused loopback TCP ports. It stops only the child processes and DB container it created. A hosted Azure namespace is not needed; the Azure connection is for the local Azure Service Bus emulator. Broker topology and namespace keys are randomized per case and must be dedicated to tests.

Every cross scenario launches two backend processes (A and B) and two real client processes:

1. Register a fresh test user, then subscribe with the generated hub. Assert a distinct backend process and authentication on both HTTP and WSS (for WSS, authenticate via B and connect via A).
2. Server B sends void/Task callbacks by user and session to client A. Server B returns a streaming response from A including a 300 KB item and verifies the late final item. WSS additionally exercises bidirectional hub streaming with a 300 KB input.
3. Dispose a remote stream after its first item; the client checks its producer cleanup. A second client on B, with its own account, asserts it receives **no** targeted or stream callbacks.
4. Insert an opaque synthetic value via the real one-shot FabricClient session handoff API at A, consume on B, reject a second consume. No real authentication cookie is exposed.
5. Check that a Task targeted at a nonexistent session fails explicitly as no receiver (not a silent success or ordinary timeout).
6. Kill only server A, start a replacement process using the same test configuration, wait for the still-running client to reconnect and verify a fresh cross-server callback from B. For WSS require a new real subscription acknowledgement.
7. Broadcast to both clients, proving delivery to distinct backend processes and detecting leaked targeted messages.

Logs are left in a unique temporary directory named `gapi-backplane-*`; all data/credentials are synthetic and the database is disposable. Existing Fabric/no-Fabric and AutoBus endpoint suites remain in their original projects and are not replaced by this matrix.
