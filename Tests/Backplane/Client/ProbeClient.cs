using gAPI.Core.Client.Interfaces;
using gAPI.Core.Ids;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using Xunit;

namespace gAPI.Test.Backplane;

internal sealed record ConnectionSnapshot(string Manager, long FabricConnection, long ClientConnection, int SubscriptionGeneration = 0);

internal static class ProbeClient
{
    internal static async Task RunAsync(IServiceProvider services, IConfiguration config,
        Func<ConnectionSnapshot?> snapshot, ChannelReader<string> messages, bool duplex, CancellationToken ct)
    {
        var authenticated = services.GetRequiredService<IClientAuthenticatedHttpClient>();
        Assert.True(await authenticated.IsAuthenticatedAsync(ct));
        var user = Assert.IsType<UserId>(authenticated.UserId);
        using var http = services.GetRequiredService<IHttpClientFactory>().CreateClient("WithCookies");
        http.Timeout = TimeSpan.FromSeconds(45);
        var a = RequireLoopback(config["Probe:ServerA"]);
        var b = RequireLoopback(config["Probe:ServerB"]);
        Assert.NotEqual(a, b);
        var runId = config["Probe:RunId"]!;
        Assert.False(string.IsNullOrWhiteSpace(runId));
        var ownRole = config["Probe:Role"]!;
        var initial = await WaitForSnapshotAsync(snapshot, previous: null, ct);

        if (ownRole == "Observer")
        {
            // Observer is its own console process attached to backend B and a different user/session.
            Console.WriteLine("OBSERVER READY");
            await ExpectMessagesAsync("all-" + runId, messages, ct);
            await Task.Delay(750, ct);
            Assert.False(messages.TryRead(out var unexpected), "Targeted traffic leaked to another user: " + unexpected);
            Console.WriteLine("OBSERVER PASSED");
            return;
        }

        Assert.Equal("Probe", ownRole);
        var pidA = await ProcessIdAsync(a);
        var pidB = await ProcessIdAsync(b);
        Assert.NotEqual(pidA, pidB);
        Assert.NotEqual(Environment.ProcessId, pidA);
        Assert.NotEqual(Environment.ProcessId, pidB);
        Console.WriteLine($"Real separate backends: {pidA} and {pidB}");

        // Distinct backend process B initiates all callbacks to the live client on backend A.
        await ExpectRouteAsync("session", "session-" + runId, pidB);
        await ExpectMessagesAsync("session-" + runId, messages, ct);
        await ExpectRouteAsync("user", "user-" + runId, pidB);
        await ExpectMessagesAsync("user-" + runId, messages, ct);

        // A 300 KB response crosses normal broker size boundaries, then a later item must arrive.
        var streamed = await ExpectRouteAsync("stream", "stream-" + runId, pidB);
        Assert.Equal(new[] { "stream-" + runId, new string('z', 300_000), "finished" }, streamed);
        Assert.Equal("invoke-stream-" + runId, await messages.ReadAsync(ct));
        if (duplex)
        {
            var echoed = await ExpectRouteAsync("duplex", "duplex-" + runId, pidB);
            Assert.Equal(new[] { "duplex-" + runId, new string('y', 300_000), "finished" }, echoed);
            Assert.Equal("duplex-start", await messages.ReadAsync(ct));
        }

        var canceled = await ExpectRouteAsync("cancel", "hold-" + runId, pidB);
        Assert.Equal(new[] { "hold-" + runId }, canceled);
        Assert.Equal("invoke-hold-" + runId, await messages.ReadAsync(ct));
        Assert.Equal("cleanup-hold-" + runId, await messages.ReadAsync(ct));
        Console.WriteLine("Cross-backend target routing, void/task, streaming and cancellation passed");

        // Synthetic one-shot handoff, at the same interface used for the real WSS authentication handshake.
        var handoff = SessionId.New().Value;
        using (var place = await RequestAsync(HttpMethod.Post, a, $"/test/backplane/cache/{handoff}/{runId}"))
            place.EnsureSuccessStatusCode();
        using (var fetched = await RequestAsync(HttpMethod.Get, b, $"/test/backplane/cache/{handoff}"))
        {
            fetched.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await fetched.Content.ReadAsStringAsync(ct));
            Assert.Equal(runId, json.RootElement.GetProperty("value").GetString());
        }
        using (var consumed = await RequestAsync(HttpMethod.Get, b, $"/test/backplane/cache/{handoff}"))
        {
            consumed.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await consumed.Content.ReadAsStringAsync(ct));
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("value").ValueKind);
        }
        Console.WriteLine("Cross-backend one-time session handoff passed");

        using (var missing = await RequestAsync(HttpMethod.Get, b, $"/test/backplane/route?mode=missing&value={runId}"))
        {
            Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);
            using var json = JsonDocument.Parse(await missing.Content.ReadAsStringAsync(ct));
            var error = json.RootElement.GetProperty("error").GetString()!;
            Assert.True(error.Contains("receiver", StringComparison.OrdinalIgnoreCase) ||
                        error.Contains("no fabric connection", StringComparison.OrdinalIgnoreCase) ||
                        error.Contains("no backplane", StringComparison.OrdinalIgnoreCase) ||
                        error.Contains("no client", StringComparison.OrdinalIgnoreCase),
                "A missing receiver must be reported explicitly: " + error);
        }

        // The script kills ONLY server A, then starts a fresh process with its same test config.
        // This client stays alive and must re-establish its generated subscription itself.
        Console.WriteLine("RECONNECT REQUESTED");
        var reconnected = await WaitForSnapshotAsync(snapshot, initial, ct);
        Assert.NotEqual(initial, reconnected);
        var newPidA = await ProcessIdAsync(a);
        Assert.NotEqual(pidA, newPidA);
        Assert.Equal(pidB, await ProcessIdAsync(b));
        await ExpectRouteAsync("session", "reconnect-" + runId, pidB);
        await ExpectMessagesAsync("reconnect-" + runId, messages, ct);
        Console.WriteLine("Backend process restart and callback after reconnect passed");

        // Broadcast must reach both live clients on different processes; the observer
        // simultaneously rejects any of the preceding targeted/streaming messages.
        await ExpectRouteAsync("all", "all-" + runId, pidB);
        await ExpectMessagesAsync("all-" + runId, messages, ct);
        Console.WriteLine("CROSS-BACKEND PASSED");

        async Task<int> ProcessIdAsync(Uri server)
        {
            using var response = await RequestAsync(HttpMethod.Get, server, "/test-process-id");
            response.EnsureSuccessStatusCode();
            return int.Parse(await response.Content.ReadAsStringAsync(ct));
        }

        async Task<string[]> ExpectRouteAsync(string mode, string value, int expectedPid)
        {
            using var response = await RequestAsync(HttpMethod.Get, b, $"/test/backplane/route?mode={mode}&value={Uri.EscapeDataString(value)}");
            var body = await response.Content.ReadAsStringAsync(ct);
            Assert.True(response.IsSuccessStatusCode, $"{mode}: {response.StatusCode} {body}");
            using var json = JsonDocument.Parse(body);
            Assert.Equal(expectedPid, json.RootElement.GetProperty("process").GetInt32());
            Assert.Equal(user.Value, json.RootElement.GetProperty("user").GetString());
            Assert.Equal(authenticated.SessionId.Value, json.RootElement.GetProperty("session").GetString());
            return json.RootElement.GetProperty("values").EnumerateArray().Select(x => x.GetString()!).ToArray();
        }

        async Task<HttpResponseMessage> RequestAsync(HttpMethod method, Uri server, string relative)
        {
            using var request = new HttpRequestMessage(method, new Uri(server, relative));
            request.Headers.Add("X-SessionId", authenticated.SessionId.Value);
            // The very same generated named HTTP client carries the real account cookie;
            // HTTP and WSS port separation does not bypass authentication.
            return await http.SendAsync(request, ct);
        }
    }

    internal static async Task ExpectMessagesAsync(string value, ChannelReader<string> messages, CancellationToken ct)
    {
        // The void and Task callbacks are independently scheduled by the generated code.
        // Do not demand callback execution order, but demand both exact values and no extras.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var received = new[] { await messages.ReadAsync(timeout.Token), await messages.ReadAsync(timeout.Token) };
        Assert.Equal(new[] { "task-" + value, "void-" + value }, received.Order(StringComparer.Ordinal).ToArray());
    }

    private static async Task<ConnectionSnapshot> WaitForSnapshotAsync(Func<ConnectionSnapshot?> snapshot, ConnectionSnapshot? previous, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            var value = snapshot();
            if (value is not null && value.FabricConnection >= 0 && value.ClientConnection >= 0 && value.Manager != "Local" &&
                (previous == null || (value.Manager != previous.Manager || value.FabricConnection != previous.FabricConnection || value.ClientConnection != previous.ClientConnection) &&
                    (previous.SubscriptionGeneration == 0 || value.SubscriptionGeneration > previous.SubscriptionGeneration)))
                return value;
            await Task.Delay(50, timeout.Token);
        }
    }

    private static Uri RequireLoopback(string? value)
    {
        var uri = new Uri(value ?? throw new InvalidOperationException("Missing probe backend."));
        if (!uri.IsLoopback || uri.Scheme != "http")
            throw new InvalidOperationException("Probe backends must be loopback HTTP.");
        return uri;
    }
}
