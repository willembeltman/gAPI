extern alias WssExampleClient;

using System.Net;
using Microsoft.AspNetCore.Http;
using System.Runtime.CompilerServices;
using gAPI.Core.Client.Config;
using gAPI.Core.Client.Interfaces;
using gAPI.Core.Client.Wss;
using gAPI.Core.Interfaces;
using gAPI.Core.Server.Config;
using gAPI.Core.Server.Fabric;
using gAPI.Example.Shared.WssPublic;
using gAPI.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using gAPI.Core.Server.Entities;
using Xunit;
using ExampleClient = WssExampleClient::gAPI.Generated;

namespace gAPI.Test.WssWithoutFabric;

public sealed class WssWithoutFabricTests
{
    [Fact]
    public async Task StandaloneServer_CanAuthenticateInvokeStreamAndCallClientHub()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;

        // Match the existing loopback fixtures: local HTTP uses development cookie policy.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        var serverConfig = new ServerConfig("http://localhost",
            DefaultConnectionString: "wss-standalone-" + Guid.NewGuid().ToString("N"),
            FabricConnectionString: null, UseMemoryDatabase: true);
        AddAutoWssServerExtension.AddAutoWssServer(builder.Services, serverConfig);
        AddAutoAuthServerExtension.AddAutoAuthServer(builder.Services, serverConfig);

        await using var app = builder.Build();
        MapAutoWssServerExtension.MapAutoWssServer(app);
        MapAutoAuthServerExtension.MapAutoAuthServer(app);
        await app.StartAsync(ct);

        var fabric = app.Services.GetRequiredService<FabricClient>();
        Assert.Null(fabric.Config.FabricConnectionString);
        Assert.Null(app.Services.GetService<BusFabricClient>());

        var endpoint = new Uri(app.Urls.Single());
        var clientConfig = new ClientConfig(endpoint.GetLeftPart(UriPartial.Authority),
            new UriBuilder(endpoint) { Scheme = "ws" }.Uri.GetLeftPart(UriPartial.Authority));
        var services = new ServiceCollection().AddLogging();
        ExampleClient.AddAutoAuthClientExtension.AddAutoAuthClient(services, clientConfig);
        ExampleClient.AddAutoWssClientExtension.AddAutoWssClient(services, clientConfig);
        var navigation = new TestNavigation();
        services.AddSingleton<IUriNavigationManager>(navigation);
        await using var client = services.BuildServiceProvider();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var suffix = Guid.NewGuid().ToString("N");
        const string password = "Local-example-only!42";
        var registered = await client.GetRequiredService<IAccountServiceApi>()
            .RegisterAsync("wss-" + suffix, suffix + "@example.test", password, password, ct);
        Assert.True(registered.Success, $"Local test account registration failed: {registered.Error}");

        var connection = Assert.IsAssignableFrom<WssClientConnection>(client.GetRequiredService<IWssClientConnection>());
        connection.Start(lifetime.Token);
        try
        {
            await connection.WaitForConnectionAsync(ct);
            while (connection.ClientConnectionId.Value < 0)
                await Task.Delay(20, ct);

            Assert.Equal("Local", connection.FabricManagerId.Value);
            Assert.Equal(-1, connection.FabricConnectionId.Value);

            var api = client.GetRequiredService<IWssApi>();
            Assert.False(string.IsNullOrWhiteSpace(await api.GetAuthenticatedUserId(ct)));
            Assert.Equal(suffix, await api.InvokeTask(suffix, ct));

            navigation.Path = "second-page?secret=ignored";

            // Concurrent liveness probes must all receive a pong without disconnecting.
            var checks = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => connection.CheckConnectionAsync(ct)));
            Assert.All(checks, result => Assert.True(result));
            Assert.Null(await api.EchoNullableGuid(null, ct));
            Assert.Equal(Guid.Empty, await api.EchoNullableGuid(Guid.Empty, ct));

            var received = new List<string>();
            await foreach (var item in api.InvokeList("local stream", ct))
                received.Add(item);
            Assert.Equal(new[] { "1", "2", "3" }, received);

            var expectedBytes = Enumerable.Range(0, 1_100_000).Select(i => (byte)i).ToArray();
            Assert.Equal(expectedBytes, await api.DownloadBytes(expectedBytes.Length, ct));
            Assert.Equal(new byte[] { 1, 2 }, await api.EchoBytes(42, new byte[] { 1, 2 }, 2, ct));
            Assert.Equal(expectedBytes, await api.EchoBytes(42, expectedBytes, expectedBytes.Length, ct));
            // A large IFormFile must be streamed in bounded packets, not packed inline.
            var fileBytes = new byte[7 * 1024 * 1024];
            new Random(42).NextBytes(fileBytes);
            using var fileStream = new MemoryStream(fileBytes);
            var file = new FormFile(fileStream, 0, fileBytes.Length, "file", "large.bin")
            {
                Headers = new HeaderDictionary(),
                ContentType = "application/octet-stream",
                ContentDisposition = "form-data; name=file; filename=large.bin"
            };
            file.Headers["X-Form-Test"] = "metadata";
            Assert.Equal(fileBytes, await api.EchoFormFile("upload", file, [1, 2, 3], ct));
            Assert.Equal(fileBytes.LongLength, await api.NullableFormFileLength(file, ct));
            Assert.Null(await api.NullableFormFileLength(null, ct));
            using var emptyStream = new MemoryStream();
            var emptyFile = new FormFile(emptyStream, 0, 0, "file", "empty.bin")
            {
                Headers = new HeaderDictionary(),
                ContentType = "application/octet-stream"
            };
            Assert.Equal(0L, await api.NullableFormFileLength(emptyFile, ct));
            await api.SendFormFile(file, ct);
            await using (var upload = new MemoryStream(expectedBytes, writable: false))
                Assert.Equal(expectedBytes.LongLength, await api.CountStream(upload, ct));
            await using (var stream = await api.DownloadStream(expectedBytes.Length, ct))
            {
                Assert.False(stream.CanSeek);
                using var output = new MemoryStream();
                await stream.CopyToAsync(output, ct);
                Assert.Equal(expectedBytes, output.ToArray());
            }
            await using (var stream = await api.DownloadStream(expectedBytes.Length, ct))
            {
                var prefix = new byte[53];
                Assert.Equal(prefix.Length, await stream.ReadAsync(prefix, ct));
                Assert.Equal(expectedBytes[..prefix.Length], prefix);
            }
            Assert.Equal(suffix, await api.InvokeTask(suffix, ct));

            var binaryItems = new List<byte[]>();
            await foreach (var item in api.VideoFeedTest(ct))
                binaryItems.Add(item.ToArray());
            Assert.Equal(3, binaryItems.Count);
            Assert.Empty(binaryItems[0]);
            Assert.Equal(expectedBytes, binaryItems[1]);
            Assert.Equal(new byte[] { 33, 99 }, binaryItems[2]);

            var echoed = new List<byte[]>();
            await foreach (var item in api.EchoBinaryItems(Upload(expectedBytes), ct))
                echoed.Add(item);
            Assert.Equal(3, echoed.Count);
            Assert.Empty(echoed[0]);
            Assert.Equal(expectedBytes, echoed[1]);
            Assert.Equal(new byte[] { 7 }, echoed[2]);

            // The server calls the real generated hub proxy for the authenticated session.
            var hub = new PongHub();
            Assert.Single(await ((ExampleClient.IClientConnection)connection).SubscribeAsync(hub, ct));
            api.Ping(suffix);
            Assert.Equal(suffix, await hub.Received.Task.WaitAsync(TimeSpan.FromSeconds(6), ct));

            Assert.False(fabric.IsConnected);
            var sample = fabric.ApiTraffic.Capture(1);
            Assert.True(sample.WssCalls >= 2);
            Assert.True(sample.HttpRequests > 0);
            Assert.Equal(sample.WssCalls, sample.WssCallsTotal);
            Assert.True(sample.WssReceivedBytes > 0);
            Assert.True(sample.WssSentBytes > 0);

            // Count logical calls once, not ping/pong packets, state refreshes or file chunks.
            var dbFactory = app.Services.GetRequiredService<IDbContextFactory<AuthenticationDbContext<AuthUser>>>();
            var analyticsDeadline = DateTime.UtcNow.AddSeconds(5);
            while (true)
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                var requests = await db.UserIpSessionTokenRouteRequests
                    .Include(a => a.UserIpSessionTokenRoute).ThenInclude(a => a!.Route)
                    .ToListAsync(ct);
                var methodCounts = requests.Where(a => a.Method.Length != 0).GroupBy(a => a.Method)
                    .ToDictionary(g => g.Key, g => g.Sum(a => a.Count));
                var invokeCount = methodCounts.Where(a => a.Key.StartsWith("WSS ") && a.Key.EndsWith("/InvokeTask")).Sum(a => a.Value);
                var fileCount = methodCounts.Where(a => a.Key.StartsWith("WSS ") && a.Key.EndsWith("/EchoFormFile")).Sum(a => a.Value);
                var binaryCount = methodCounts.Where(a => a.Key.StartsWith("WSS ") && a.Key.EndsWith("/EchoBytes")).Sum(a => a.Value);
                if (invokeCount >= 2 && fileCount >= 1 && binaryCount >= 2)
                {
                    Assert.Equal(2, invokeCount);
                    Assert.Equal(1, fileCount);
                    Assert.Equal(2, binaryCount);
                    var invokes = requests.Where(a => a.Method.EndsWith("/InvokeTask")).ToArray();
                    Assert.Equal(new[] { "/first-page", "/second-page" }, invokes.Select(a => WebUtility.UrlDecode(a.UserIpSessionTokenRoute!.Route!.RouteName!)).Order().ToArray());
                    break;
                }
                Assert.True(DateTime.UtcNow < analyticsDeadline, "Observed analytics: " + string.Join(", ", methodCounts.Select(a => $"{a.Key}={a.Value}")));
                await Task.Delay(50, ct);
            }
        }
        finally
        {
            await lifetime.CancelAsync();
        }
    }

    private sealed class TestNavigation : IUriNavigationManager
    {
        public string Path { get; set; } = "first-page";
        public string GetPathAndQuery() => Path;
    }

    private static async IAsyncEnumerable<byte[]> Upload(byte[] value)
    {
        yield return [];
        await Task.Yield();
        yield return value;
        yield return [7];
    }

    private sealed class PongHub : IWssHub
    {
        public TaskCompletionSource<string> Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Pong(string value) => Received.TrySetResult(value);
        public Task ReceiveNullableGuid(Guid? value, CancellationToken ct) => throw new NotSupportedException();
        public void Ping(string value) => throw new NotSupportedException();
        public void SendAndForget(string message, CancellationToken ct) => throw new NotSupportedException();
        public Task Send(string message, CancellationToken ct) => throw new NotSupportedException();
        public Task SendWithList(IAsyncEnumerable<string> list, CancellationToken ct) => throw new NotSupportedException();
        public IAsyncEnumerable<string> InvokeList(string message, CancellationToken ct) => throw new NotSupportedException();
        public IAsyncEnumerable<string> InvokeListWithList(IAsyncEnumerable<string> list, CancellationToken ct) => throw new NotSupportedException();
    }
}
