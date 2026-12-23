# AutoAPI endpoints

The example API and hub contracts come directly from `Example/gAPI.Example.Shared.ApiPublic`. The new `Shared` project contains only the additional bus relay contract for the remote process.

- `Client`: a real console application running the existing AutoAPI streaming and binary/multipart assertions, and the example API/hub calls through the standard generated client/auth registration.
- `ServerWithoutBus`: a real web application using the ordinary `AddAutoApiServer` and `AddAutoAuthServer` calls. No AutoBus generator or provider is referenced.
- `ServerWithBus`: a real web application sharing the same endpoint implementation; adds ordinary `AddAutoBus` registration and relays the existing bus download/echo methods.
- `Bus`: a separate console application with an `IHostedBusService` implementing the relay. The process IDs are asserted to differ from both Server and Client.
- `Fabric`: standalone routing and/or ServiceBus host.

Run from this directory in PowerShell:

```powershell
.\run.ps1                # direct endpoints, no AutoBus
.\run.ps1 -Fabric        # endpoints through Fabric, no AutoBus
.\run.ps1 -Bus           # direct endpoints, separate Fabric ServiceBus
.\run.ps1 -Fabric -Bus   # endpoints and separate AutoBus through Fabric
```

All database operations use EF's in-memory database and generated account registration. No real data is accessed. The launcher builds the selected projects, starts the separate executables, and then runs the Client executable. It only terminates processes it started. Use `-SkipBuild` after building all projects to run again. The fixed loopback ports are 18081 (API), 18084 (Fabric health), 32494 (Fabric routing), 32696 (Fabric service bus); the launcher will fail rather than reuse an unrelated existing listener. Logs are written to a unique temporary directory and its path is printed.

For debugging in Visual Studio, launch the matching Server and, if required, Fabric and Bus, then launch Client with `--RunWithFabric true` and/or `--RunBusTests true`. Both Server projects have `WithoutFabric` and `WithFabric` launch profiles. The bus relay routes return NotSupportedException on ServerWithoutBus and are tested only when AutoBus is enabled.

The SSE host currently does not raise `IHostedHubService.OnSubscribedAsync`; the Client therefore waits for the genuine `SseClientSubscription.Initialized` and checks whether the Fabric routing handshake matches the requested configuration. It does not fabricate a lifecycle callback.
