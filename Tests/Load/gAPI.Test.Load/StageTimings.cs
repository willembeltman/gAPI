using System.Globalization;

internal sealed class StageTimings
{
    private readonly LatencyHistogram serverWork = new();
    private readonly LatencyHistogram workerWork = new();
    private readonly LatencyHistogram fabricRoundtripOutsideWorker = new();
    private readonly LatencyHistogram wssRoundtripOutsideHandler = new();
    private long serverTotal, workerTotal, fabricTotal, wssTotal;

    public static (long Server, long Bus, long Worker) Parse(string reply, string expectedEcho)
    {
        const int echoOffset = 51;
        if (reply.Length < echoOffset || reply[16] != ':' || reply[33] != ':' || reply[50] != ':' ||
            !reply.AsSpan(echoOffset).SequenceEqual(expectedEcho) ||
            !TryTicks(reply.AsSpan(0, 16), out var server) ||
            !TryTicks(reply.AsSpan(17, 16), out var bus) ||
            !TryTicks(reply.AsSpan(34, 16), out var worker) || worker > bus || bus > server)
            throw new InvalidOperationException("The selected route returned an invalid timing response.");
        return (server, bus, worker);
    }

    private static bool TryTicks(ReadOnlySpan<char> value, out long ticks) =>
        long.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ticks) && ticks >= 0;

    public void Record((long Server, long Bus, long Worker) sample, TimeSpan endToEnd)
    {
        Record(serverWork, ref serverTotal, sample.Server - sample.Bus);
        Record(workerWork, ref workerTotal, sample.Worker);
        Record(fabricRoundtripOutsideWorker, ref fabricTotal, sample.Bus - sample.Worker);
        Record(wssRoundtripOutsideHandler, ref wssTotal, Math.Max(0, endToEnd.Ticks - sample.Server));
    }

    private static void Record(LatencyHistogram histogram, ref long total, long ticks)
    {
        histogram.Record(TimeSpan.FromTicks(ticks));
        Interlocked.Add(ref total, ticks);
    }

    public void Print(LoadRoute route)
    {
        static void Line(string label, LatencyHistogram histogram, long total) =>
            Console.WriteLine($"{label} ms: mean={TimeSpan.FromTicks(total).TotalMilliseconds / histogram.Count:F3}, " +
                $"p50={histogram.Percentile(0.50):F1}, p95={histogram.Percentile(0.95):F1}, p99={histogram.Percentile(0.99):F1}.");

        Line("Server handler outside bus call", serverWork, serverTotal);
        if (route == LoadRoute.Fabric)
        {
            Line("Worker handler", workerWork, workerTotal);
            Line("Bus round trip outside worker handler", fabricRoundtripOutsideWorker, fabricTotal);
        }
        Line("WebSocket round trip outside server handler", wssRoundtripOutsideHandler, wssTotal);
    }
}
