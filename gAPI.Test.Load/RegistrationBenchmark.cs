using System.Collections.Concurrent;
using System.Diagnostics;
using gAPI.Core.Client.Config;
using Microsoft.Extensions.Logging;

internal static class RegistrationBenchmark
{
    public static async Task<int> RunAsync(Uri endpoint, int count, int parallelism, CancellationToken ct,
        LoadClient?[]? retainForWebSockets = null)
    {
        // The generated account API is registered alongside the WSS clients, but this test never starts a socket.
        var ws = new UriBuilder(endpoint) { Scheme = "ws", Port = endpoint.Port };
        var config = new ClientConfig(endpoint.GetLeftPart(UriPartial.Authority), ws.Uri.GetLeftPart(UriPartial.Authority),
            MinimumLogLevel: LogLevel.Error);
        // Warm the auth path and establish the source IP record before we time concurrent registration.
        if (retainForWebSockets is null)
        {
            using var warmup = CancellationTokenSource.CreateLinkedTokenSource(ct);
            warmup.CancelAfter(TimeSpan.FromSeconds(30));
            await using var account = await LoadClient.RegisterAsync(config, -1, warmup.Token);
        }

        Console.WriteLine($"PostgreSQL registration: {count:N0} attempts; up to {parallelism:N0} in flight.");
        var successful = new LatencyHistogram();
        var errors = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        var active = 0;
        var peak = 0;
        var retained = 0;
        var elapsed = Stopwatch.StartNew();

        await Parallel.ForEachAsync(Enumerable.Range(0, count),
            new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = ct },
            async (index, token) =>
            {
                var inFlight = Interlocked.Increment(ref active);
                int seen;
                while (inFlight > (seen = Volatile.Read(ref peak)) &&
                    Interlocked.CompareExchange(ref peak, inFlight, seen) != seen) { }

                var started = Stopwatch.GetTimestamp();
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(30));
                    var account = await LoadClient.RegisterAsync(config, index, timeout.Token);
                    successful.Record(Stopwatch.GetElapsedTime(started));
                    if (retainForWebSockets is not null)
                    {
                        var slot = Interlocked.Increment(ref retained) - 1;
                        if (slot < retainForWebSockets.Length)
                        {
                            retainForWebSockets[slot] = account;
                            return;
                        }
                    }

                    await account.DisposeAsync();
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    var cause = ex switch
                    {
                        LoadRegistrationException => ex.Message,
                        OperationCanceledException => "Timeout",
                        HttpRequestException { StatusCode: { } status } => $"HTTP {(int)status}",
                        _ => ex.GetType().Name
                    };
                    errors.AddOrUpdate(cause, 1, (_, value) => value + 1);
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            });

        Console.WriteLine($"Registered: {successful.Count:N0}/{count:N0}; failed: {count - successful.Count:N0}; " +
            $"peak in flight: {peak:N0}; {successful.Count / elapsed.Elapsed.TotalSeconds:N1} successful/s " +
            $"over {elapsed.Elapsed.TotalSeconds:F2}s.");
        if (successful.Count > 0)
            Console.WriteLine($"Registration latency ms: p50={successful.Percentile(0.50):F1}, " +
                $"p95={successful.Percentile(0.95):F1}, p99={successful.Percentile(0.99):F1}.");
        foreach (var error in errors.OrderBy(pair => pair.Key))
            Console.WriteLine($"register:{error.Key}: {error.Value:N0}");

        return successful.Count == count ? 0 : 1;
    }
}
