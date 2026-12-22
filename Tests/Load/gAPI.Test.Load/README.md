# gAPI load test

The opt-in console starts a disposable local Aspire topology: authenticated gAPI WebSocket client → dedicated load-test WSS API → Fabric/AutoBus → separate echo worker → response. It uses its own loopback listeners and in-memory test accounts. It does not accept a URL to target an existing installation. No external service, Docker container, or live database is used.

From the gAPI solution directory:

```powershell
dotnet run --project Tests/Load/gAPI.Test.Load -- --clients 8 --hold 3 --seconds 5
dotnet run --project Tests/Load/gAPI.Test.Load -- --clients 10000 --hold 30 --seconds 60 --connect-parallelism 32
```

The first command is a smoke run; the second is an explicit capacity run, never part of ordinary tests. The dedicated load-test server uses a disposable EF in-memory authentication database. The runner reports `Registered` first, `Authenticated` for WebSocket admission second, and only then measures requests through the dedicated `ILoadBus`. Registration uses the normal gAPI endpoint with a bounded test-only allowance; the examples retain their original limits. After the idle hold, each client issues one request at a time for the traffic interval. The result prints admissions, idle connection floor, successful requests/sec, p50/p95/p99, errors and reconnections. A nonzero exit means the target was not sustained or a request failed. Use Ctrl+C to cancel the run and tear down its topology.

A single-PC run includes load-generator overhead (the default WebSocket receive buffer alone is about 5 GiB at 10,000 clients, before server-side buffers). It is a useful baseline, not evidence that 20,000 clients fit, nor that the same number fit across Kubernetes nodes. Collect per-process CPU, working set and network metrics with your OS monitoring during the run.

For the separate Docker server and a load generator on a second PC, see [two-machine load test](../gAPI.Test.Load.Server/README.md).

### Compare direct WebSocket and Fabric under load

Use `--route both` to run a direct WebSocket echo on the test server, followed by the existing WebSocket-to-Fabric-to-worker echo. Both phases reuse the same authenticated sockets, send the same size of request and response, and get their own throughput, percentiles and error totals. Each phase has the same idle hold and traffic duration. Fabric stays connected in both cases; only the direct test call skips sending work to the bus. Run either phase alone with `--route direct` or `--route fabric` (the default).

```powershell
dotnet run --project Tests/Load/gAPI.Test.Load -- --clients 4 --hold 1 --seconds 2 --route both
```

For the two-machine test, add `--route both` to the LAN client command. Build the client and rebuild/recreate the test-server stack from the same revision before comparing.

### Server-initiated pushes to connected WebSocket clients

`--scenario push` starts the same local Aspire test stack. After
authentication each client subscribes its hub and registers its own session.
One loopback-only test-control request then starts the workload. During the
measurement the API itself invokes each client's hub through the **Fabric
WebSocket route**, not the AutoBus worker. The client returns exactly one
correlated item. The server times that round trip, including stream completion,
on its own clock. Each client is warmed first and has at most one push in flight
during the measurement.

```powershell
dotnet run --project Tests/Load/gAPI.Test.Load -c Release -- --scenario push --clients 4 --hold 1 --seconds 3
dotnet run --project Tests/Load/gAPI.Test.Load -c Release -- --scenario push --clients 500 --connect-parallelism 32 --hold 3 --seconds 30
```

The runner reports successful pushes/s, p50/p95/p99, errors, final connection
count and reconnects. Registration, subscription and warm-up are outside
the timed window; outstanding calls can finish after the window. This is
per-session round-trip latency under offered load, **not** one-way send or
broadcast latency. The scenario cannot target a remote or production server.

### Attribute latency in the direct and Fabric echo routes

Add `--scenario timings` to use the timed echo methods. The ordinary echo and
registration scenarios are unchanged. The timed routes use identical request
sizes and identical WebSocket response sizes. Each round warms the selected
route on every authenticated socket before it starts. Run the existing
single-machine Aspire stack without `--server`:

```powershell
dotnet run --project Tests/Load/gAPI.Test.Load -c Release -- --scenario timings --route both --clients 100 --connect-parallelism 32 --hold 3 --seconds 30
dotnet run --project Tests/Load/gAPI.Test.Load -c Release -- --scenario timings --route both --clients 1000 --connect-parallelism 32 --hold 3 --seconds 30
```

All timings are elapsed durations, measured with each process's own monotonic
clock. They return with the same echo, which the client checks against the
unique request payload. The runner reports four non-overlapping components
for each successful round trip, subtracting times **per request** before
aggregating:

- **Server handler outside bus call:** validation and handler overhead
  before the call and after the reply, excluding the timing reply's encoding.
- **Worker handler:** validation and construction of the worker echo.
- **Bus round trip outside worker handler:** service-bus round trip minus
  worker-handler time. This includes queueing, framing, transport, Fabric
  forwarding, and scheduling in either direction.
- **WebSocket round trip outside server handler:** end-to-end minus server
  handler; includes both wire directions, dispatch and response handling.

Means are additive up to timer rounding; percentiles are not. This does not
separate one-way bus transit from the return, or isolate queueing from socket
work. The load generator and services share a host; the numbers are not a
multi-host capacity claim. See [the issue #61 results](FABRIC-ISSUE-61.md).


### Interactive console

From `Tests/Load/gAPI.Test.Load` run `dotnet run -c Release` in a terminal (or start the project in Visual Studio). Choose a scenario, client count, connection parallelism, measurement time and any scenario-specific options. The menu shows the selected run and starts nothing until you choose Start. A redirected run without options exits without starting a load test; pass normal flags for scripts, or use `--interactive` to explicitly request the menu.

The PostgreSQL workload still requires a disposable local PostgreSQL instance and `GAPI_LOAD_DB_PASSWORD`, or the isolated test server and `GAPI_LOAD_RUN_ID`. See the [server README](../gAPI.Test.Load.Server/README.md) for setup.
