# gAPI load test

The opt-in console starts a disposable local Aspire topology: authenticated gAPI WebSocket client → dedicated load-test WSS API → Fabric/AutoBus → separate echo worker → response. It uses its own loopback listeners and in-memory test accounts. It does not accept a URL to target an existing installation. No external service, Docker container, or live database is used.

From the gAPI solution directory:

```powershell
dotnet run --project gAPI.Test.Load -- --clients 8 --hold 3 --seconds 5
dotnet run --project gAPI.Test.Load -- --clients 10000 --hold 30 --seconds 60 --connect-parallelism 32
```

The first command is a smoke run; the second is an explicit capacity run, never part of ordinary tests. The dedicated load-test server uses a disposable EF in-memory authentication database. The runner reports `Registered` first, `Authenticated` for WebSocket admission second, and only then measures requests through the dedicated `ILoadBus`. Registration uses the normal gAPI endpoint with a bounded test-only allowance; the examples retain their original limits. After the idle hold, each client issues one request at a time for the traffic interval. The result prints admissions, idle connection floor, successful requests/sec, p50/p95/p99, errors and reconnections. A nonzero exit means the target was not sustained or a request failed. Use Ctrl+C to cancel the run and tear down its topology.

A single-PC run includes load-generator overhead (the default WebSocket receive buffer alone is about 5 GiB at 10,000 clients, before server-side buffers). It is a useful baseline, not evidence that 20,000 clients fit, nor that the same number fit across Kubernetes nodes. Collect per-process CPU, working set and network metrics with your OS monitoring during the run.

For the separate Docker server and a load generator on a second PC, see [two-machine load test](../gAPI.Test.Load.Server/README.md).

### Compare direct WebSocket and Fabric under load

Use `--route both` to run a direct WebSocket echo on the test server, followed by the existing WebSocket-to-Fabric-to-worker echo. Both phases reuse the same authenticated sockets, send the same size of request and response, and get their own throughput, percentiles and error totals. Each phase has the same idle hold and traffic duration. Fabric stays connected in both cases; only the direct test call skips sending work to the bus. Run either phase alone with `--route direct` or `--route fabric` (the default).

```powershell
dotnet run --project gAPI.Test.Load -- --clients 4 --hold 1 --seconds 2 --route both
```

For the two-machine test, add `--route both` to the LAN client command. Build the client and rebuild/recreate the test-server stack from the same revision before comparing.
