using System.Net;
using System.Net.Sockets;
using gAPI.Core.Server.Collections;
using gAPI.Core.Server.Config;
using gAPI.Core.Server.Dashboard;
using gAPI.Core.Server.Fabric;
using gAPI.Core.Server.Logs;
using gAPI.Fabric.Server.Config;
using gAPI.Fabric.Server.Monitoring;
using gAPI.Fabric.Server.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace gAPI.Test.WssWithoutFabric;

public sealed class ApiTrafficTests
{
    [Fact]
    public void Capture_DrainsOnlyIntervalAndPreservesTotals()
    {
        var traffic = new ApiTrafficMetrics();
        var user = Guid.NewGuid();
        traffic.RecordHttp(403, 100, 25, 30, user.ToString(), "opaque-session");
        traffic.RecordWssCall(user.ToString(), "another-session");
        traffic.RecordWssReceived(74);
        traffic.RecordWssSent(91);
        var sample = traffic.Capture(3);
        Assert.Equal(1, sample.HttpRequests);
        Assert.Equal(1, sample.WssCalls);
        Assert.Equal(1, sample.HttpRejected);
        Assert.Equal(2, sample.PeakActorCalls);
        Assert.Equal(user, sample.PeakUserId);
        Assert.Equal(1, sample.ActiveActors);
        Assert.Equal(74, sample.WssReceivedBytes);
        Assert.Equal(91, sample.WssSentBytes);
        Assert.Equal(25, sample.HttpDeclaredReceivedBytes);
        Assert.Equal(30, sample.HttpDeclaredSentBytes);
        var empty = traffic.Capture(0);
        Assert.Equal(0, empty.HttpRequests);
        Assert.Equal(0, empty.WssCalls);
        Assert.Equal(1, empty.HttpRequestsTotal);
        Assert.Equal(1, empty.WssCallsTotal);
        Assert.Null(empty.PeakUserId);
    }

    [Fact]
    public void WireAndAlarm_AreBoundedAndDoNotIncludeSession()
    {
        var traffic = new ApiTrafficMetrics();
        for (int i = 0; i < 10; i++) traffic.RecordHttp(500, 140, 50, null, null, "secret-session-id");
        var sample = traffic.Capture(2) with { WindowMilliseconds = 5000 };
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true)) ApiTrafficSnapshotWire.Write(writer, sample);
        Assert.DoesNotContain("secret-session-id", System.Text.Encoding.UTF8.GetString(stream.ToArray()));
        stream.Position = 0;
        using var reader = new BinaryReader(stream);
        Assert.Equal(sample, ApiTrafficSnapshotWire.Read(reader));
        var now = DateTimeOffset.UtcNow;
        var status = ApiTrafficEvaluator.Evaluate(sample, now, new FabricConfig());
        Assert.Equal(ApiTrafficLevel.Alarm, status.Level);
        Assert.Equal(ApiTrafficLevel.Stale, ApiTrafficEvaluator.GetFreshStatus(status, now.AddSeconds(16)).Level);
        Assert.Equal(ApiTrafficLevel.Alarm, ApiTrafficEvaluator.GetFreshStatus(status, now.AddSeconds(5)).Level);
    }

    [Fact]
    public async Task Fabric_PollsAndPublishesSameAlarmSnapshotToBothDashboards()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var ct = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        var manager = new FabricManager(NullLoggerFactory.Instance, new FabricConfig { ApiWarningActorPerSecond = 0.1, ApiAlarmActorPerSecond = 0.2 });
        var client = new FabricClient(new SessionCache(), new StreamingCache(), new ServerLogQueue(), new ServerConnectionCollection(), new ServiceSubscriptionCollection(), NullLoggerFactory.Instance,
            new ServerConfig("http://localhost", FabricConnectionString: $"Server=127.0.0.1;Port={endpoint.Port}"));
        try
        {
            client.Start(ct);
            manager.StartNewFabricHost(await listener.AcceptTcpClientAsync(ct));
            await client.WaitForConnectionAsync(ct);
            var user = Guid.NewGuid();
            for (int i = 0; i < 20; i++) client.ApiTraffic.RecordWssCall(user.ToString(), "same-session");
            FabricDashboardSnapshot snapshot;
            while (true)
            {
                snapshot = manager.GetDashboardSnapshot();
                if (snapshot.Connections.Any(c => c.ApiTraffic?.Traffic.WssCallsTotal == 20)) break;
                await Task.Delay(50, ct);
            }
            var connection = Assert.Single(snapshot.Connections);
            Assert.Equal(ApiTrafficLevel.Alarm, connection.ApiTraffic!.Level);
            Assert.Equal(20, connection.ApiTraffic.Traffic.WssCalls);
            Assert.Equal(user, Assert.Single(snapshot.TrafficAlerts!).UserId);
            // Rendering twice does not drain the newly published sample or alarm history.
            var second = manager.GetDashboardSnapshot();
            Assert.Equal(connection.ApiTraffic, Assert.Single(second.Connections).ApiTraffic);
            Assert.Single(second.TrafficAlerts!);
        }
        finally
        {
            await timeout.CancelAsync();
            await client.DisposeAsync();
            await manager.DisposeAsync();
        }
    }
}
