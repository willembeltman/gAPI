using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using gAPI.Core.Ids;
using gAPI.Generated;
using gAPI.Test.Load.Public;

namespace gAPI.Test.Load.Server;

public sealed class PushBenchmark(IConfiguration configuration, ILoadPushHubContext hubs)
{
    private readonly Dictionary<int, SessionId> targets = [];
    private readonly object gate = new();
    private bool started;

    private bool Enabled => configuration.GetValue<bool>("UseMemoryDatabase") &&
        configuration.GetValue<bool>("LoadTest:PushEnabled") &&
        !string.IsNullOrEmpty(configuration.GetConnectionString("FabricConnection"));

    public void Add(int index, SessionId session)
    {
        if (!Enabled || index is < 0 or >= 10_000 || string.IsNullOrEmpty(session.Value))
            throw new InvalidOperationException("Push load is not enabled for this session.");
        lock (gate)
        {
            if (started || !targets.TryAdd(index, session))
                throw new InvalidOperationException("Push target already registered or the run already started.");
        }
    }

    public async Task<IResult> StartAsync(HttpContext http, int clients, int seconds)
    {
        var address = http.Connection.RemoteIpAddress;
        if (address?.IsIPv4MappedToIPv6 == true) address = address.MapToIPv4();
        if (!Enabled || address is null || !IPAddress.IsLoopback(address) ||
            configuration["LoadTest:RunId"] is not { Length: > 0 } key ||
            !string.Equals(http.Request.Headers["X-Load-Run"].ToString(), key, StringComparison.Ordinal))
            return Results.NotFound();
        if (clients is < 1 or > 10_000 || seconds is < 1 or > 120)
            return Results.BadRequest();

        KeyValuePair<int, SessionId>[] snapshot;
        lock (gate)
        {
            if (started || targets.Count != clients || targets.Values.Distinct().Count() != clients)
                return Results.Conflict();
            started = true;
            snapshot = [.. targets.OrderBy(p => p.Key)];
        }

        return Results.Ok(await RunAsync(snapshot, seconds, http.RequestAborted));
    }

    private async Task<PushLoadSummary> RunAsync(KeyValuePair<int, SessionId>[] snapshot, int seconds, CancellationToken ct)
    {
        var peers = snapshot.Select(p => (Index: p.Key, Hub: hubs.ToSession(p.Value, TimeSpan.FromSeconds(6)))).ToArray();
        var errors = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        try
        {
            var warmTime = Stopwatch.StartNew();
            var warmed = 0;
            await Parallel.ForEachAsync(peers, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 32 },
                async (peer, token) =>
                {
                    try
                    {
                        await VerifyEchoAsync(peer.Hub, FormattableString.Invariant($"{peer.Index:D5}:00000000"), token);
                        Interlocked.Increment(ref warmed);
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    {
                        errors.AddOrUpdate("warmup:" + ex.GetType().Name, 1, (_, n) => n + 1);
                    }
                });
            warmTime.Stop();
            if (warmed != peers.Length)
                return new(warmed, warmTime.Elapsed.TotalSeconds, 0, 0, 0, 0, 0, 0, new(errors));

            long failed = 0;
            var latencies = new Latency();
            using var trafficStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var loops = peers.Select(async peer =>
            {
                await ready.Task;
                var ordinal = 0;
                while (!trafficStop.IsCancellationRequested)
                {
                    var payload = FormattableString.Invariant($"{peer.Index:D5}:{++ordinal:D8}");
                    var timestamp = Stopwatch.GetTimestamp();
                    try
                    {
                        await VerifyEchoAsync(peer.Hub, payload, ct);
                        latencies.Record(Stopwatch.GetElapsedTime(timestamp));
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        Interlocked.Increment(ref failed);
                        errors.AddOrUpdate("request:" + ex.GetType().Name, 1, (_, n) => n + 1);
                        await Task.Delay(50, ct);
                    }
                }
            }).ToArray();

            var elapsed = Stopwatch.StartNew();
            trafficStop.CancelAfter(TimeSpan.FromSeconds(seconds));
            ready.SetResult();
            await Task.WhenAll(loops);
            return new(warmed, warmTime.Elapsed.TotalSeconds, latencies.Count, failed, elapsed.Elapsed.TotalSeconds,
                latencies.Percentile(0.5), latencies.Percentile(0.95), latencies.Percentile(0.99), new(errors));
        }
        finally
        {
            foreach (var peer in peers)
                (peer.Hub as IDisposable)?.Dispose();
        }
    }

    private static async Task VerifyEchoAsync(ILoadPushHub hub, string payload, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        var seen = false;
        await foreach (var echoed in hub.EchoPush(payload, timeout.Token).WithCancellation(timeout.Token))
        {
            if (seen || !string.Equals(echoed, payload, StringComparison.Ordinal))
                throw new InvalidOperationException("Invalid client push response.");
            seen = true;
        }
        timeout.Token.ThrowIfCancellationRequested();
        if (!seen) throw new InvalidOperationException("No client push response.");
    }

    private sealed class Latency
    {
        private readonly long[] buckets = new long[60_001];
        private long count;
        public long Count => Interlocked.Read(ref count);

        public void Record(TimeSpan duration)
        {
            var bucket = (int)Math.Clamp(Math.Ceiling(duration.TotalMilliseconds * 10), 0, buckets.Length - 1);
            Interlocked.Increment(ref buckets[bucket]);
            Interlocked.Increment(ref count);
        }

        public double Percentile(double percentile)
        {
            var threshold = (long)Math.Ceiling(Count * percentile);
            long seen = 0;
            for (var index = 0; index < buckets.Length; index++)
            {
                seen += buckets[index];
                if (seen >= threshold) return index / 10.0;
            }
            return (buckets.Length - 1) / 10.0;
        }
    }
}
