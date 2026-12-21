using System.Globalization;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using gAPI.Generated;
using gAPI.Test.Load.Public;

internal static class PushLoad
{
    public static async Task<int> RunAsync(LoadClient[] clients, LoadOptions options, Uri endpoint, string runId, CancellationToken ct)
    {
        Console.WriteLine($"Subscribing {clients.Length:N0} authenticated clients to the push hub.");
        await Parallel.ForEachAsync(clients,
            new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = options.ConnectParallelism },
            async (client, token) =>
            {
                using var admission = CancellationTokenSource.CreateLinkedTokenSource(token);
                admission.CancelAfter(TimeSpan.FromSeconds(30));
                var hub = new LoadPushHub(client.Index);
                var subscriptions = await ((IClientConnection)client.Connection).SubscribeAsync(hub, admission.Token);
                if (subscriptions.Count() != 1)
                    throw new InvalidOperationException("Expected one push hub subscription.");
                await client.Api.RegisterPushTarget(runId, client.Index, admission.Token);
            });

        Console.WriteLine("Route: server-initiated Fabric → WebSocket client invoke (one echoed item).");
        Console.WriteLine($"Traffic: {options.Seconds}s, one push in flight per authenticated client.");
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
        var parameters = FormattableString.Invariant($"/_gapi_load/push?clients={clients.Length}&seconds={options.Seconds}");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, parameters));
        request.Headers.Add("X-Load-Run", runId);
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var summary = await response.Content.ReadFromJsonAsync<PushLoadSummary>(ct)
            ?? throw new InvalidOperationException("The push benchmark returned no summary.");

        Console.WriteLine($"Warm-up (excluded from traffic): {summary.Warmed:N0}/{clients.Length:N0} in {summary.WarmupSeconds:F2}s.");
        if (summary.MeasuredSeconds > 0)
            Console.WriteLine($"Completed {summary.Completed:N0}; failed {summary.Failed:N0}; " +
                $"{summary.Completed / summary.MeasuredSeconds:N1} successful/s over {summary.MeasuredSeconds:F2}s.");
        if (summary.Completed > 0)
            Console.WriteLine($"Latency ms: p50={summary.P50Ms:F1}, p95={summary.P95Ms:F1}, p99={summary.P99Ms:F1}.");
        var online = clients.Count(client => client.Connection.IsConnected);
        var reconnected = clients.Count(client => client.Connection.ClientConnectionId != client.InitialConnectionId);
        Console.WriteLine($"Final connected: {online:N0}; reconnected since admission: {reconnected:N0}.");
        foreach (var (key, value) in summary.Errors.OrderBy(item => item.Key))
            Console.WriteLine($"{key}: {value:N0}");

        return summary.Warmed == clients.Length && online == clients.Length && reconnected == 0 &&
            summary.Failed == 0 && summary.Completed > 0 ? 0 : 1;
    }

    private sealed class LoadPushHub(int index) : ILoadPushHub
    {
        private readonly string prefix = index.ToString("D5", CultureInfo.InvariantCulture) + ":";

        public async IAsyncEnumerable<string> EchoPush(string payload, [EnumeratorCancellation] CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (payload.Length != 14 || !payload.StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidOperationException("The push targeted a different client.");
            yield return payload;
            await Task.CompletedTask;
        }
    }
}
