# gAPI load test on two machines

On the test server, from the gAPI solution directory in PowerShell:

```powershell
$env:GAPI_LOAD_RUN_ID = [guid]::NewGuid().ToString('N')
$env:GAPI_LOAD_BIND_IP = '192.168.1.42' # replace with this server's actual private IPv4 address
$env:GAPI_LOAD_PORT = '18080'
docker compose -f Tests/Load/gAPI.Test.Load.Server/compose.yaml build fabric
docker compose -f Tests/Load/gAPI.Test.Load.Server/compose.yaml up -d --no-build
```

All three services use the image built by the fabric service. Only WSS is published. Fabric and the worker are not reachable from outside the Compose network. Accounts are registered through gAPI in a dedicated, disposable EF in-memory database. Registration is reported separately from opening WebSockets and from call throughput. Restart the stack between large runs to reset the test database and registration allowance. Leave out the bind IP for a same-machine smoke test on `127.0.0.1`.

On the second computer, use the same source revision with .NET 11:

```powershell
$env:GAPI_LOAD_RUN_ID = '<same run key as the server>'
dotnet run --project Tests/Load/gAPI.Test.Load -- --server http://192.168.1.42:18080 --clients 4 --hold 1 --seconds 2
```

Use the published address of your test server. The client refuses public IP addresses and checks the server's signed proof before it registers accounts or opens load connections. Start with four clients and check that all connected, calls succeeded, and no reconnects were reported. Then increase in steps (e.g. 100, 1,000, 5,000, 10,000). The fully local Aspire mode remains the default when you omit `--server`.

Use this only on a trusted isolated LAN. HTTP/WebSocket are not encrypted here. If needed, allow TCP 18080 in the server firewall only from the load-client IP; do not forward the port from a router or expose this stack publicly.

Tear down the test stack and discard the in-memory accounts:

```powershell
docker compose -f Tests/Load/gAPI.Test.Load.Server/compose.yaml down
```

## PostgreSQL registration benchmark

The ordinary WebSocket load test still defaults to the in-memory database.
The registration variant uses a separate PostgreSQL 18 database with a Docker
volume and no published database port. It opens no WebSockets and sends no
Fabric calls. The client must verify a PostgreSQL-specific, run-key-signed
proof before calling the real gAPI registration API.

From the gAPI solution directory, on the **test server**:

```powershell
$env:GAPI_LOAD_RUN_ID = [guid]::NewGuid().ToString('N')
$env:GAPI_LOAD_DB_PASSWORD = [guid]::NewGuid().ToString('N')
$env:GAPI_LOAD_PORT = '18081'
# Only for a trusted second PC: set GAPI_LOAD_BIND_IP to the server's private IPv4.
docker compose -p gapi-load-registration -f Tests/Load/gAPI.Test.Load.Server/compose.yaml -f Tests/Load/gAPI.Test.Load.Server/compose.registration.yaml build fabric
docker compose -p gapi-load-registration -f Tests/Load/gAPI.Test.Load.Server/compose.yaml -f Tests/Load/gAPI.Test.Load.Server/compose.registration.yaml up -d --no-build
```

On the **load client** (use the same run key, not the database password):

```powershell
$env:GAPI_LOAD_RUN_ID = Read-Host 'Run key'
dotnet run -c Release --no-launch-profile --project Tests/Load/gAPI.Test.Load -- --server http://127.0.0.1:18081 --registrations 32 --registration-parallelism 8
```

For a second PC, replace localhost with the configured server LAN address.
Keep this HTTP test stack on an isolated network. The runner creates one
unmeasured warm-up account, then makes the requested number of registrations
with no retries. It reports peak in-flight attempts at the client, successful
registrations per second, latency percentiles and failures grouped by reason.
To find the knee, keep the same attempt count and vary the concurrency, for
example 1, 4, 8, 16 and 32. Recreate the test database between comparison runs
if prior account count or registration allowance would affect the result.

Stop only this benchmark and remove its disposable database volume:

```powershell
docker compose -p gapi-load-registration -f Tests/Load/gAPI.Test.Load.Server/compose.yaml -f Tests/Load/gAPI.Test.Load.Server/compose.registration.yaml down -v
```

### Phased comparison in one run

Use the PostgreSQL stack above, then run:

```powershell
dotnet run -c Release --no-launch-profile --project Tests/Load/gAPI.Test.Load -- --server http://127.0.0.1:18081 --scenario phased --clients 4 --registrations 32 --registration-parallelism 8 --hold 1 --seconds 2
```

The runner prepares baseline accounts and authenticates outside the timing.
It then measures direct WebSocket and WebSocket through Fabric, closes the
baseline sockets, and runs the separate PostgreSQL registration workload.
It connects a same-sized group from the newly registered accounts, waits
for authentication, and makes one unmeasured call per route on each socket.
Finally it measures direct, Fabric, and direct again, in that order. All
WebSocket rounds have the same message sizes, timing, and one in-flight
request per client. If a full cohort cannot be connected and warmed, no
partial comparison is reported. Use at least as many registrations as
WebSocket clients. The standalone registration and WebSocket modes are
unchanged.

## Mixed workload (PostgreSQL + authenticated WebSockets + service bus)

This is a separate scenario. Keep the existing route-specific benchmarks for
raw call cost. The mixed scenario answers a different question: how the
system behaves with many connected users who spend most of their time idle.

Use the same isolated Docker stack, with the additional workload override:

```powershell
$env:GAPI_LOAD_RUN_ID = [guid]::NewGuid().ToString('N')
$env:GAPI_LOAD_DB_PASSWORD = [guid]::NewGuid().ToString('N')
$env:GAPI_LOAD_PORT = '18082'
$stack = @('-p', 'gapi-load-workload', '-f', 'Tests/Load/gAPI.Test.Load.Server/compose.yaml', '-f', 'Tests/Load/gAPI.Test.Load.Server/compose.registration.yaml', '-f', 'Tests/Load/gAPI.Test.Load.Server/compose.workload.yaml')
docker compose @stack build fabric
docker compose @stack up -d --no-build
dotnet run -c Release --no-launch-profile --project Tests/Load/gAPI.Test.Load -- --scenario workload --server http://127.0.0.1:18082 --clients 24 --hold 1 --seconds 20
dotnet run -c Release --no-launch-profile --project Tests/Load/gAPI.Test.Load -- --scenario workload --server http://127.0.0.1:18082 --clients 1000 --connect-parallelism 8 --hold 3 --seconds 120
docker compose @stack down -v
```

With a second load machine, use the test server's private address and the same
run key. Do not copy the database password to the load machine. For a single
machine without containers, start a **fresh, disposable PostgreSQL instance**
bound to loopback on a non-default port. Create the database and role
`gapi_registration_test`, set `GAPI_LOAD_DB_PASSWORD` to its password, and use
`--postgres-port PORT` in place of `--server URL`. Aspire runs the real WSS
server, Fabric and bus worker as local processes in this mode. Do not point
the test at a development or production database.

- Setup registers disposable accounts, then logs each in from a new browser
  session before opening its WebSocket. After connecting, each account gets one
  256-byte activity row and reads its own latest activity.
- In the timed phase, per-user action schedules are staggered and repeat a mix
  of 17 recent-activity reads, two inserts and one service-bus round trip per
  20 actions. There is one in-flight request per user, with seeded 6–14-second
  think time after each reply. A short run may not sample every action for
  every user. Reads return up to eight rows from a per-user PostgreSQL index.
- Reports login, first read, steady-state read/write/bus, and final logout
  separately, including counts and p50/p95/p99, plus errors and reconnects.
  Setup, teardown and registration are not counted as steady-state throughput.
  This models one workload; it is not a maximum-throughput or client-capacity
  claim.
