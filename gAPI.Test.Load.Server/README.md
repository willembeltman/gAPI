# gAPI load test on two machines

On the test server, from the gAPI solution directory in PowerShell:

```powershell
$env:GAPI_LOAD_RUN_ID = [guid]::NewGuid().ToString('N')
$env:GAPI_LOAD_BIND_IP = '192.168.1.42' # replace with this server's actual private IPv4 address
$env:GAPI_LOAD_PORT = '18080'
docker compose -f gAPI.Test.Load.Server/compose.yaml build fabric
docker compose -f gAPI.Test.Load.Server/compose.yaml up -d --no-build
```

All three services use the image built by the fabric service. Only WSS is published. Fabric and the worker are not reachable from outside the Compose network. Accounts are registered through gAPI in a dedicated, disposable EF in-memory database. Registration is reported separately from opening WebSockets and from call throughput. Restart the stack between large runs to reset the test database and registration allowance. Leave out the bind IP for a same-machine smoke test on `127.0.0.1`.

On the second computer, use the same source revision with .NET 11:

```powershell
$env:GAPI_LOAD_RUN_ID = '<same run key as the server>'
dotnet run --project gAPI.Test.Load -- --server http://192.168.1.42:18080 --clients 4 --hold 1 --seconds 2
```

Use the published address of your test server. The client refuses public IP addresses and checks the server's signed proof before it registers accounts or opens load connections. Start with four clients and check that all connected, calls succeeded, and no reconnects were reported. Then increase in steps (e.g. 100, 1,000, 5,000, 10,000). The fully local Aspire mode remains the default when you omit `--server`.

Use this only on a trusted isolated LAN. HTTP/WebSocket are not encrypted here. If needed, allow TCP 18080 in the server firewall only from the load-client IP; do not forward the port from a router or expose this stack publicly.

Tear down the test stack and discard the in-memory accounts:

```powershell
docker compose -f gAPI.Test.Load.Server/compose.yaml down
```
