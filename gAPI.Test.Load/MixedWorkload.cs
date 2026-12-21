using System.Collections.Concurrent;
using System.Diagnostics;

internal static class MixedWorkload
{
    public static async Task<int> RunAsync(LoadClient[] clients, LoadOptions options, string runId,
        LatencyHistogram logins, CancellationToken ct)
    {
        var landing = new LatencyHistogram();
        var reads = new LatencyHistogram();
        var writes = new LatencyHistogram();
        var bus = new LatencyHistogram();
        var logoffs = new LatencyHistogram();
        var errors = new ConcurrentDictionary<string, long>();
        var tokens = new string?[clients.Length];
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = options.ConnectParallelism, CancellationToken = ct };

        await Parallel.ForEachAsync(Enumerable.Range(0, clients.Length), parallel, async (i, _) =>
        {
            var client = clients[i];
            var seed = Payload(client.Index, 0);
            if (!await Measure("seed", null, token => client.Api.AppendActivity(runId, seed, token)))
                return;
            tokens[i] = seed;
            await Measure("landing read", landing, token => VerifyRecent(client, seed, token));
        });
        if (!errors.IsEmpty)
        {
            ReportErrors();
            return 1;
        }

        // Prove the exact database and worker paths before timing (even for a very short smoke run).
        await VerifyBus(clients[0], "worker-ready", ct);
        if (options.HoldSeconds > 0)
            await Task.Delay(TimeSpan.FromSeconds(options.HoldSeconds), ct);

        Console.WriteLine($"Mixed PostgreSQL workload: {clients.Length:N0} active clients for {options.Seconds}s; " +
            "85% recent reads, 10% writes, 5% service bus, one action every 6–14s per client.");
        var start = Stopwatch.GetTimestamp();
        await Task.WhenAll(clients.Select(Traffic));
        var elapsed = Stopwatch.GetElapsedTime(start);
        var reconnected = clients.Count(client => !client.Connection.IsConnected ||
            client.Connection.ClientConnectionId != client.InitialConnectionId);

        await Parallel.ForEachAsync(clients, parallel, async (client, _) =>
        {
            await Measure("logoff", logoffs, client.LogoffAsync);
        });

        Print("Login (setup)", logins);
        Print("Landing read (setup)", landing);
        Print("Recent reads", reads);
        Print("Writes", writes);
        Print("Service bus", bus);
        Print("Logoff (teardown)", logoffs);
        var completed = reads.Count + writes.Count + bus.Count;
        Console.WriteLine($"Steady state: {completed:N0} completed, {completed / elapsed.TotalSeconds:N1}/s over {elapsed.TotalSeconds:F2}s; reconnects/disconnects: {reconnected:N0}.");
        ReportErrors();
        return errors.IsEmpty && reconnected == 0 && completed > 0 ? 0 : 1;

        async Task Traffic(LoadClient client, int i)
        {
            var random = new Random(unchecked(62_021 + client.Index));
            var due = TimeSpan.FromMilliseconds(random.Next(0, 10_000));
            var slot = client.Index % 20;
            var latest = tokens[i]!;
            var sequence = 0;
            while (due < TimeSpan.FromSeconds(options.Seconds))
            {
                var delay = due - Stopwatch.GetElapsedTime(start);
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, ct);
                if (Stopwatch.GetElapsedTime(start) >= TimeSpan.FromSeconds(options.Seconds))
                    break;

                switch (slot)
                {
                    case 0 or 10:
                        var payload = Payload(client.Index, ++sequence);
                        if (await Measure("write", writes, token => client.Api.AppendActivity(runId, payload, token)))
                            latest = payload;
                        break;
                    case 5:
                        await Measure("service bus", bus, token => VerifyBus(client, "activity-refresh", token));
                        break;
                    default:
                        await Measure("read", reads, token => VerifyRecent(client, latest, token));
                        break;
                }
                slot = (slot + 1) % 20;
                due = Stopwatch.GetElapsedTime(start) + TimeSpan.FromMilliseconds(random.Next(6_000, 14_001));
            }
            var remaining = TimeSpan.FromSeconds(options.Seconds) - Stopwatch.GetElapsedTime(start);
            if (remaining > TimeSpan.Zero)
                await Task.Delay(remaining, ct);
        }

        async Task VerifyRecent(LoadClient client, string latest, CancellationToken token)
        {
            var items = await client.Api.ReadRecentActivity(runId, token);
            var own = $"client-{client.Index}:";
            if (items.Length is < 1 or > 8 || items[0] != latest ||
                items.Any(item => !item.StartsWith(own, StringComparison.Ordinal)))
                throw new InvalidOperationException("Recent activity was missing, unordered, or belonged to another account.");
        }

        async Task VerifyBus(LoadClient client, string payload, CancellationToken token)
        {
            if (await client.Api.Probe(runId, payload, token) != "worker:" + payload)
                throw new InvalidOperationException("Unexpected service bus reply.");
        }

        async Task<bool> Measure(string name, LatencyHistogram? histogram, Func<CancellationToken, Task> action)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            var now = Stopwatch.GetTimestamp();
            try
            {
                await action(timeout.Token);
                histogram?.Record(Stopwatch.GetElapsedTime(now));
                return true;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                var cause = ex is LoadRegistrationException ? ex.Message : ex.GetType().Name;
                errors.AddOrUpdate($"{name}: {cause}", 1, (_, value) => value + 1);
                return false;
            }
        }

        void ReportErrors()
        {
            Console.WriteLine($"Errors: {errors.Values.Sum():N0}");
            foreach (var error in errors.OrderBy(pair => pair.Key))
                Console.WriteLine($"{error.Key}: {error.Value:N0}");
        }
    }

    private static string Payload(int client, int sequence)
    {
        var prefix = $"client-{client}:{sequence}:";
        return prefix.PadRight(256, 'x');
    }

    private static void Print(string label, LatencyHistogram histogram) =>
        Console.WriteLine(histogram.Count == 0 ? $"{label}: 0 samples" :
            $"{label}: {histogram.Count:N0}; p50={histogram.Percentile(.50):F1} ms, " +
            $"p95={histogram.Percentile(.95):F1} ms, p99={histogram.Percentile(.99):F1} ms.");
}
