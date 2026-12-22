using System.Net;
using Microsoft.AspNetCore.Http;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using gAPI.Core.Client.Config;
using gAPI.Core.Client.Interfaces;
using gAPI.Core.Client.Wss;
using gAPI.Core.Interfaces;
using gAPI.Example.Shared.WssPublic;
using gAPI.Generated;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace gAPI.Test.Integration;

[Collection(ExampleFabricCollection.Name)]
public sealed class WssExampleHandshakeTests(AutoBusFabricFixture fixture)
{
    [Fact]
    public Task AuthenticatedConnection_CanInvokeAndStream()
        => RunWithClientAsync(async (api, _, _, ct) =>
        {
            Assert.False(string.IsNullOrWhiteSpace(await api.GetAuthenticatedUserId(ct)));
            await AssertExampleStreamAsync(api, ct);
        });

    [Fact]
    public Task SocketLoss_DuringStreaming_ReconnectsWithSameAuthenticatedSession()
        => RunWithClientAsync(async (api, connection, relay, ct) =>
        {
            var userId = await api.GetAuthenticatedUserId(ct);
            var connectionId = connection.ClientConnectionId;
            var sessionId = connection.SessionId;
            var inFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var request = api.InvokeTaskWithList(HeldInput(inFlight), ct);
            await inFlight.Task.WaitAsync(ct);
            Assert.False(request.IsCompleted);

            relay.DropConnection();

            // WaitAsync's own timeout is deliberately not accepted as a canceled RPC.
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => request.WaitAsync(TimeSpan.FromSeconds(8)));
            Assert.True(request.IsCompleted, "The original in-flight RPC must end on disconnect.");

            while (!connection.IsConnected || connection.ClientConnectionId == connectionId)
                await Task.Delay(50, ct);

            Assert.Equal(sessionId, connection.SessionId);
            Assert.Equal(userId, await api.GetAuthenticatedUserId(ct));
            await AssertExampleStreamAsync(api, ct);
        });

    [Fact]
    public Task SocketLoss_CancelsServerToClientStreamWithoutWaitingForIdleTimeout()
        => RunWithClientAsync(async (api, connection, relay, ct) =>
        {
            var hub = new TestHub();
            Assert.Single(await ((gAPI.Generated.IClientConnection)connection).SubscribeAsync(hub, ct));
            var probeId = Guid.NewGuid().ToString("N");
            await api.StartHubDisconnectProbe(probeId, ct);
            await hub.AwaitingNextFrame.Task.WaitAsync(TimeSpan.FromSeconds(8), ct);

            relay.DropConnection();

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(8));
            await fixture.WaitForWssLogAsync($"Hub stream probe {probeId} cancelled on disconnect", deadline.Token);
        });

    [Fact]
    public Task NullableGuid_RoundTripsAndReachesClientHub()
        => RunWithClientAsync(async (api, connection, _, ct) =>
        {
            var hub = new TestHub();
            Assert.Single(await ((gAPI.Generated.IClientConnection)connection).SubscribeAsync(hub, ct));

            foreach (var value in new Guid?[] { null, Guid.Empty, new Guid("00112233-4455-6677-8899-aabbccddeeff") })
            {
                // The echo checks the generated API parameter and its return value.
                Assert.Equal(value, await api.EchoNullableGuid(value, ct));

                // A separate generated hub call sends the parameter from server to client.
                await api.SendNullableGuidToClient(value, ct);
                Assert.Equal(value, await hub.ReceivedGuids.Reader.ReadAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(8), ct));
            }
        });

    [Fact]
    public Task FormFile_RoundTripsOverFabric()
        => RunWithClientAsync(async (api, _, _, ct) =>
        {
            var bytes = new byte[7 * 1024 * 1024];
            new Random(42).NextBytes(bytes);
            using var source = new MemoryStream(bytes);
            var file = new FormFile(source, 0, bytes.Length, "file", "large.bin")
            {
                Headers = new HeaderDictionary(),
                ContentType = "application/octet-stream"
            };
            file.Headers["X-Form-Test"] = "metadata";
            Assert.Equal(bytes, await api.EchoFormFile("upload", file, [1, 2, 3], ct));
            Assert.Equal(bytes.LongLength, await api.NullableFormFileLength(file, ct));
            Assert.Null(await api.NullableFormFileLength(null, ct));
            await api.SendFormFile(file, ct);
        });

    private sealed class TestHub : IWssHub
    {
        public TaskCompletionSource AwaitingNextFrame { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Channel<Guid?> ReceivedGuids { get; } = Channel.CreateUnbounded<Guid?>();

        public Task ReceiveNullableGuid(Guid? value, CancellationToken ct) =>
            ReceivedGuids.Writer.WriteAsync(value, ct).AsTask();

        public async IAsyncEnumerable<string> InvokeList(string name, [EnumeratorCancellation] CancellationToken ct)
        {
            yield return "first frame";
            AwaitingNextFrame.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }

        public void SendAndForget(string message, CancellationToken ct) => throw new NotSupportedException();
        public Task Send(string message, CancellationToken ct) => throw new NotSupportedException();
        public Task SendWithList(IAsyncEnumerable<string> list, CancellationToken ct) => throw new NotSupportedException();
        public IAsyncEnumerable<string> InvokeListWithList(IAsyncEnumerable<string> list, CancellationToken ct) => throw new NotSupportedException();
        public void Ping(string v) => throw new NotSupportedException();
        public void Pong(string v) => throw new NotSupportedException();
    }

    [Fact]
    public Task CallerCancellation_DuringStreaming_LeavesTheSameSocketUsable()
        => RunWithClientAsync(async (api, connection, _, ct) =>
        {
            var connectionId = connection.ClientConnectionId;
            using var requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var active = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var request = api.InvokeTaskWithList(HeldInput(active), requestCancellation.Token);
            await active.Task.WaitAsync(ct);
            Assert.False(request.IsCompleted);

            await requestCancellation.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => request.WaitAsync(TimeSpan.FromSeconds(8)));
            Assert.True(request.IsCompleted);
            await AssertExampleStreamAsync(api, ct);
            Assert.Equal(connectionId, connection.ClientConnectionId);
        });

    private async Task RunWithClientAsync(
        Func<IWssApi, WssClientConnection, LoopbackSocketRelay, CancellationToken, Task> test)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var ct = timeout.Token;
        var endpoint = await fixture.GetWssServerAsync(ct);
        await using var relay = new LoopbackSocketRelay(endpoint);
        var config = new ClientConfig(endpoint.GetLeftPart(UriPartial.Authority), relay.WebSocketUrl);
        var services = new ServiceCollection().AddLogging();
        services.AddAutoAuthClient(config);
        services.AddAutoWssClient(config);
        // Use the example's generated client without its hosted benchmark traffic.
        await using var provider = services.BuildServiceProvider();
        using var lifecycle = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var suffix = Guid.NewGuid().ToString("N");
        var account = provider.GetRequiredService<IAccountServiceApi>();
        const string password = "Local-example-only!42";
        var registered = await account.RegisterAsync("wss-" + suffix, suffix + "@example.test", password, password, ct);
        Assert.True(registered.Success, $"Local test account registration failed: {registered.Error}");

        var connection = (WssClientConnection)provider.GetRequiredService<IWssClientConnection>();
        connection.Start(lifecycle.Token);
        try
        {
            await connection.WaitForConnectionAsync(ct);
            while (connection.ClientConnectionId.Value < 0 || connection.FabricConnectionId.Value < 0)
                await Task.Delay(50, ct);

            await test(provider.GetRequiredService<IWssApi>(), connection, relay, ct);
        }
        finally
        {
            await lifecycle.CancelAsync();
        }
    }

    private static async Task AssertExampleStreamAsync(IWssApi api, CancellationToken ct)
    {
        var received = new List<string>();
        await foreach (var item in api.InvokeList("local Aspire test", ct))
            received.Add(item);

        Assert.Equal(new[] { "1", "2", "3" }, received);
    }

    private static async IAsyncEnumerable<string> HeldInput(
        TaskCompletionSource inFlight, [EnumeratorCancellation] CancellationToken ct = default)
    {
        yield return "first item";
        inFlight.TrySetResult(); // The server received the first item and asked for another.
        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
    }

    // Only the example client's WebSocket goes through this loopback relay. HTTP and Fabric stay up.
    private sealed class LoopbackSocketRelay : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private readonly object gate = new();
        private readonly Task pump;
        private TcpClient? client;
        private TcpClient? server;

        public LoopbackSocketRelay(Uri target)
        {
            listener.Start();
            WebSocketUrl = $"ws://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
            pump = ForwardAsync(target);
        }

        public string WebSocketUrl { get; }

        public void DropConnection()
        {
            lock (gate)
            {
                if (client is null || server is null)
                    throw new InvalidOperationException("No WebSocket TCP connection is active.");

                client.Client.LingerState = new LingerOption(true, 0);
                server.Client.LingerState = new LingerOption(true, 0);
                client.Dispose();
                server.Dispose();
            }
        }

        private async Task ForwardAsync(Uri target)
        {
            while (!stop.IsCancellationRequested)
            {
                using var downstream = await listener.AcceptTcpClientAsync(stop.Token);
                using var upstream = new TcpClient();
                try
                {
                    await upstream.ConnectAsync(target.Host, target.Port, stop.Token);
                    lock (gate)
                    {
                        client = downstream;
                        server = upstream;
                    }

                    var inbound = downstream.GetStream().CopyToAsync(upstream.GetStream(), stop.Token);
                    var outbound = upstream.GetStream().CopyToAsync(downstream.GetStream(), stop.Token);
                    await Task.WhenAny(inbound, outbound);
                    downstream.Dispose();
                    upstream.Dispose();
                    await Task.WhenAll(inbound, outbound);
                }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
                {
                    // Includes the intentional TCP reset; the listener remains available for reconnect.
                }
                finally
                {
                    lock (gate)
                    {
                        client = null;
                        server = null;
                    }
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync();
            try { await pump; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally
            {
                listener.Stop();
                stop.Dispose();
            }
        }
    }
}
