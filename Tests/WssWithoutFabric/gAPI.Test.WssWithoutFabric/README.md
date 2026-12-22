# AutoWss without Fabric

Run from the solution root:

    dotnet test Tests/WssWithoutFabric/gAPI.Test.WssWithoutFabric -c Release

The test starts real generated AutoWss and AutoAuth endpoints on an ephemeral
loopback port, then uses the existing generated example client. It exercises
account registration, an authenticated call, a unary call, response streaming,
and a server-to-client hub callback. The database is in memory. There is no
Fabric connection, AutoBus registration, Aspire AppHost, container, or worker.
