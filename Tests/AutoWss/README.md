# AutoWSS independent endpoint scenarios

Projects: Client, Server, ServerWithBus, Bus, Fabric, Shared. Shared references the existing `Example/gAPI.Example.Shared.WssPublic` contracts; only a test bus contract is declared locally. Client uses the normal `AddAutoWssClient` and `AddAutoAuthClient`; the WSS hub is an `IHostedHubService`. The Bus is a separate `IHostedBusService` application; ServerWithBus uses the generated AutoBus client. No existing example is modified.

Four independent configurations are supported:

| Scenario | Server | Fabric routing | Service bus |
|---|---|---|---|
| `Local/NoBus` | Server | no | no |
| `Local/Bus` | ServerWithBus | no | yes |
| `Fabric/NoBus` | Server | yes | no |
| `Fabric/Bus` | ServerWithBus | yes | yes |

Build the six projects in Debug. From this folder, run `./Run.ps1` or `./Run.ps1 -Scenario 'Fabric/NoBus'`. Each scenario starts separate actual applications on isolated loopback ports (server 18082, Fabric HTTP 18083, Fabric routing 33494, service bus 33696). Authentication uses an isolated in-memory test database; no external database is used. Alternatively start the Fabric and Bus applications as required, run the appropriate Server, and then Client; use `--ConnectionStrings:FabricConnection=Server=localhost;Port=33494;` on Server to enable routing and `--ExpectedTopology=Fabric/Bus` on Client to select assertions.

Client checks authentication, topology, nullable GUIDs, four concurrent liveness probes, typed parameters and responses, large binary items, 7 MiB form files, stream upload/download, early stream disposal, binary streams, analytics attribution/counts, fire-and-forget and task sends, input/output and bidirectional typed streams, generated hosted hub callbacks, request cancellation and same-socket recovery. WithBus also verifies a distinct bus process and exercises endpoint calls that forward through generated AutoBus methods. Specialized existing Fabric restart and TCP-relay disconnect tests remain in their original projects and are not replaced by this executable scenario.
