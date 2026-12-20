using System.Text.Json;
using System.Diagnostics;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Xunit;
using Xunit.Abstractions;
namespace gAPI.Test.Integration;
[CollectionDefinition("Camera callback", DisableParallelization = true)]
public sealed class CameraCallbackCollection;
[Collection("Camera callback")]
public sealed class CameraDisconnectIntegrationTests(ITestOutputHelper output)
{
    [Fact]
    public async Task CanceledSilentCameraFeed_ImmediatelyFaultsTheServer()
    {
        using var overall = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var ct = overall.Token;
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.gAPI_Test_CameraAppHost>(cancellationToken: ct);
        await using var app = await builder.BuildAsync(ct);
        await app.StartAsync(ct);
        await app.ResourceNotifications.WaitForResourceAsync("camera-client", KnownResourceStates.Running, ct);
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
        var clientUrl = new Uri(app.GetEndpoint("camera-client", "http"), "/probe");
        var serverUrl = new Uri(app.GetEndpoint("camera-api", "http"), "/probe");
        var storageUrl = new Uri(app.GetEndpoint("camera-storage", "http"), "/probe");
        JsonElement client;
        while (true)
        {
            client = await ReadAsync(clientUrl, ct);
            if (client.GetProperty("canceledAt").ValueKind == JsonValueKind.String) break;
            await Task.Delay(100, ct);
        }
        var canceledAt = client.GetProperty("canceledAt").GetDateTimeOffset();
        Assert.True(client.GetProperty("connected").GetBoolean(), "The WSS connection must remain open; the test does not cancel the API call.");
        Assert.Equal(2, client.GetProperty("frames").GetInt32());
        var started = client.GetProperty("startedAt").GetDateTimeOffset();
        var first = client.GetProperty("firstAt").GetDateTimeOffset() - started;
        var second = client.GetProperty("secondAt").GetDateTimeOffset() - started;
        var stopped = canceledAt - started;
        Assert.InRange(first.TotalSeconds, 4.5, 6.5);
        Assert.InRange(second.TotalSeconds, 9.5, 11.0);
        Assert.InRange(stopped.TotalSeconds, 10.5, 12.5);
        Assert.Equal(2, (await ReadAsync(storageUrl, ct)).GetProperty("count").GetInt32());
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        JsonElement server;
        do
        {
            server = await ReadAsync(serverUrl, ct);
            if (server.GetProperty("outcome").GetString() != "pending") break;
            await Task.Delay(100, ct);
        } while (DateTimeOffset.UtcNow < deadline);
        Assert.Equal("exception", server.GetProperty("outcome").GetString());
        Assert.Equal(2, server.GetProperty("frames").GetInt32());
        Assert.True(server.GetProperty("waitingForFrame").GetBoolean(), "The exception must come from the callback stream, not storage.");
        Assert.False(server.GetProperty("runCanceled").GetBoolean(), "The independent feed runtime token must not be canceled.");
        var latency = server.GetProperty("at").GetDateTimeOffset() - canceledAt;
        Assert.True(latency >= TimeSpan.Zero && latency < TimeSpan.FromSeconds(5), $"Server observed the exception after {latency}.");
        output.WriteLine($"Callback exception: {server.GetProperty("error").GetString()}; latency: {latency.TotalMilliseconds:F1} ms; stored chunks: 2; frames at {first.TotalSeconds:F2}s and {second.TotalSeconds:F2}s; stopped at {stopped.TotalSeconds:F2}s.");
        Assert.NotEqual(typeof(TimeoutException).FullName, server.GetProperty("error").GetString());
        Assert.DoesNotContain("timed out", server.GetProperty("message").GetString() ?? "", StringComparison.OrdinalIgnoreCase);
        async Task<JsonElement> ReadAsync(Uri url, CancellationToken token)
        {
            using var response = await http.GetAsync(url, token);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            return json.RootElement.Clone();
        }
    }

    [Fact]
    public async Task CameraClientExit_AfterTwoFramesWhileMoveNextIsPending_FaultsTheServer()
    {
        using var overall = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var ct = overall.Token;
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.gAPI_Test_CameraAppHost>(
            ["--CameraTestMode=silent-after-two"], ct);
        await using var app = await builder.BuildAsync(ct);
        await app.StartAsync(ct);
        await app.ResourceNotifications.WaitForResourceAsync("camera-client", KnownResourceStates.Running, ct);
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
        var clientUrl = app.GetEndpoint("camera-client", "http");
        var apiUrl = app.GetEndpoint("camera-api", "http");
        var storageUrl = app.GetEndpoint("camera-storage", "http");

        JsonElement client;
        while (true)
        {
            client = await Read(clientUrl, "/probe");
            if (client.GetProperty("frames").GetInt32() == 2 &&
                (await Read(storageUrl, "/probe")).GetProperty("count").GetInt32() == 2 &&
                (await Read(apiUrl, "/pending-move")).GetBoolean()) break;
            await Task.Delay(25, ct);
        }

        Assert.True(client.GetProperty("connected").GetBoolean());
        Assert.Equal(2, client.GetProperty("frames").GetInt32());
        Assert.Contains((await Read(apiUrl, "/active-cameras")).EnumerateArray(),
            camera => camera.GetString() == "test-camera");

        using var process = Process.GetProcessById(client.GetProperty("pid").GetInt32());
        Assert.Equal("gAPI.Test.CameraClient", process.ProcessName);
        var stoppedAt = DateTimeOffset.UtcNow;
        process.Kill();
        await process.WaitForExitAsync(ct);

        JsonElement server;
        do
        {
            server = await Read(apiUrl, "/probe");
            if (server.GetProperty("outcome").GetString() != "pending") break;
            await Task.Delay(25, ct);
        } while (DateTimeOffset.UtcNow < stoppedAt.AddSeconds(1));

        Assert.Equal("exception", server.GetProperty("outcome").GetString());
        Assert.True(server.GetProperty("waitingForFrame").GetBoolean());
        Assert.True(server.GetProperty("exceptionFromMoveNext").GetBoolean(), "MoveNext itself must throw; disposal is not enough.");
        Assert.False(server.GetProperty("runCanceled").GetBoolean());
        Assert.Equal(2, server.GetProperty("frames").GetInt32());
        Assert.NotEqual(typeof(TimeoutException).FullName, server.GetProperty("error").GetString());
        Assert.DoesNotContain("timed out", server.GetProperty("message").GetString() ?? "", StringComparison.OrdinalIgnoreCase);
        var latency = server.GetProperty("at").GetDateTimeOffset() - stoppedAt;
        Assert.InRange(latency, TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Assert.False((await Read(apiUrl, "/pending-move")).GetBoolean());
        Assert.Empty((await Read(apiUrl, "/active-cameras")).EnumerateArray());
        output.WriteLine($"Pending MoveNext after two stored frames faulted after {latency.TotalMilliseconds:F1} ms.");

        async Task<JsonElement> Read(Uri endpoint, string path)
        {
            using var response = await http.GetAsync(new Uri(endpoint, path), ct);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return json.RootElement.Clone();
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task CameraClientExit_DuringSilentCameraFeed_ImmediatelyFaultsTheServer(bool holdSecondWrite, bool gracefulStop)
    {
        using var overall = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var ct = overall.Token;
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.gAPI_Test_CameraAppHost>(["--CameraTestMode=crash", $"--CameraHoldSecondWrite={holdSecondWrite}"], ct);
        await using var app = await builder.BuildAsync(ct);
        await app.StartAsync(ct);
        await app.ResourceNotifications.WaitForResourceAsync("camera-client", KnownResourceStates.Running, ct);
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
        var clientUrl = new Uri(app.GetEndpoint("camera-client", "http"), "/probe");
        var serverUrl = new Uri(app.GetEndpoint("camera-api", "http"), "/probe");
        var storageUrl = new Uri(app.GetEndpoint("camera-storage", "http"), "/probe");
        JsonElement client;
        while (true)
        {
            client = await ReadAsync(clientUrl, ct);
            if (client.GetProperty("frames").GetInt32() >= 2 &&
                client.GetProperty("secondAt").ValueKind == JsonValueKind.String) break;
            await Task.Delay(50, ct);
        }
        var started = client.GetProperty("startedAt").GetDateTimeOffset();
        var first = client.GetProperty("firstAt").GetDateTimeOffset() - started;
        var second = client.GetProperty("secondAt").GetDateTimeOffset() - started;
        Assert.InRange(first.TotalSeconds, 4.5, 6.5);
        Assert.InRange(second.TotalSeconds, 9.5, 11.0);
        Assert.Equal(2, client.GetProperty("frames").GetInt32());
        Assert.Equal(JsonValueKind.Null, client.GetProperty("canceledAt").ValueKind);
        Assert.True(client.GetProperty("connected").GetBoolean());
        while ((await ReadAsync(storageUrl, ct)).GetProperty("count").GetInt32() < 2)
        {
            Assert.True(DateTimeOffset.UtcNow < started.AddSeconds(11), "The second chunk was not stored before the stop.");
            await Task.Delay(20, ct);
        }
        var activeUrl = new Uri(serverUrl, "/active-cameras");
        Assert.Contains((await ReadAsync(activeUrl, ct)).EnumerateArray(),
            camera => camera.GetString() == "test-camera");
        var remaining = started.AddSeconds(11) - DateTimeOffset.UtcNow;
        if (remaining > TimeSpan.Zero) await Task.Delay(remaining, ct);
        var pid = client.GetProperty("pid").GetInt32();
        using var process = Process.GetProcessById(pid);
        Assert.Equal("gAPI.Test.CameraClient", process.ProcessName);
        Assert.False(process.HasExited, "The test client must still be running before the abrupt stop.");
        var stoppedAt = DateTimeOffset.UtcNow;
        Assert.InRange((stoppedAt - started).TotalSeconds, 10.8, 12.5);
        if (gracefulStop)
        {
            using var stopped = await http.PostAsync(new Uri(clientUrl, "/stop"), null, ct);
            stopped.EnsureSuccessStatusCode();
        }
        else
        {
            process.Kill(); // OS process termination: no graceful shutdown or token cancellation.
            await process.WaitForExitAsync(ct);
            Assert.True(process.HasExited);
        }
        if (holdSecondWrite)
        {
            // Give the server time to observe socket closure while there is no pending MoveNext.
            await Task.Delay(TimeSpan.FromMilliseconds(150), ct);
            using var released = await http.PostAsync(new Uri(storageUrl, "/release-second-write"), null, ct);
            released.EnsureSuccessStatusCode();
        }
        // The assertion deadline does not cancel the underlying API feed.
        var deadline = stoppedAt.AddSeconds(1);
        JsonElement server;
        do
        {
            server = await ReadAsync(serverUrl, ct);
            if (server.GetProperty("outcome").GetString() != "pending") break;
            await Task.Delay(25, ct);
        } while (DateTimeOffset.UtcNow < deadline);
        Assert.False(ct.IsCancellationRequested, "The test deadline must not cause the result.");
        var outcome = server.GetProperty("outcome").GetString();
        Assert.True(outcome == "exception",
            $"The API must observe the exception within one second. Outcome={outcome}; active cameras: {(await ReadAsync(activeUrl, ct)).GetRawText()}.");
        Assert.Equal(2, server.GetProperty("frames").GetInt32());
        Assert.True(server.GetProperty("waitingForFrame").GetBoolean(), "The exception must come from the callback MoveNext, not storage.");
        Assert.False(server.GetProperty("runCanceled").GetBoolean(), "The independent feed runtime token must not be canceled.");
        Assert.NotEqual(typeof(TimeoutException).FullName, server.GetProperty("error").GetString());
        Assert.DoesNotContain("timed out", server.GetProperty("message").GetString() ?? "", StringComparison.OrdinalIgnoreCase);
        var latency = server.GetProperty("at").GetDateTimeOffset() - stoppedAt;
        Assert.True(latency >= TimeSpan.Zero && latency < TimeSpan.FromSeconds(1), $"Server observed the exception after {latency}.");
        Assert.Empty((await ReadAsync(activeUrl, ct)).EnumerateArray());
        output.WriteLine($"Camera exit (graceful: {gracefulStop}, write held: {holdSecondWrite}): callback exception {server.GetProperty("error").GetString()}, latency {latency.TotalMilliseconds:F1} ms; frames {first.TotalSeconds:F2}s and {second.TotalSeconds:F2}s; stop {(stoppedAt - started).TotalSeconds:F2}s; process exited: {process.HasExited}.");
        async Task<JsonElement> ReadAsync(Uri url, CancellationToken token)
        {
            using var response = await http.GetAsync(url, token);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            return json.RootElement.Clone();
        }
    }
}