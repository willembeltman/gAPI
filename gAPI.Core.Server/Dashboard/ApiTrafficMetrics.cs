using System.Diagnostics;

namespace gAPI.Core.Server.Dashboard;

// One collector per API connection to Fabric. No database or network work on request paths.
public sealed class ApiTrafficMetrics
{
    private long HttpTotal, WssTotal, Http, Wss, HttpFailures, HttpRejected, WssFailures;
    private long HttpRx, HttpTx, WssRx, WssTx, HttpElapsed;
    private long LastSample = Stopwatch.GetTimestamp();
    private readonly object Gate = new();
    private readonly Dictionary<(Guid? User, string Session), long> Actors = new();
    private const int ActorLimit = 2048;

    public void RecordHttp(int status, long elapsedMs, long? received, long? sent, string? user, string? session)
    {
        Interlocked.Increment(ref HttpTotal);
        Interlocked.Increment(ref Http);
        if (status >= 500) Interlocked.Increment(ref HttpFailures);
        if (status is 401 or 403 or 429) Interlocked.Increment(ref HttpRejected);
        Interlocked.Add(ref HttpElapsed, Math.Max(0, elapsedMs));
        Interlocked.Add(ref HttpRx, Math.Max(0, received ?? 0));
        Interlocked.Add(ref HttpTx, Math.Max(0, sent ?? 0));
        RecordActor(user, session);
    }

    public void RecordWssCall(string? user, string? session)
    {
        Interlocked.Increment(ref WssTotal);
        Interlocked.Increment(ref Wss);
        RecordActor(user, session);
    }

    public void RecordWssFailure() => Interlocked.Increment(ref WssFailures);
    public void RecordWssReceived(long bytes) => Interlocked.Add(ref WssRx, Math.Max(0, bytes));
    public void RecordWssSent(long bytes) => Interlocked.Add(ref WssTx, Math.Max(0, bytes));

    private void RecordActor(string? user, string? session)
    {
        Guid? userId = Guid.TryParse(user, out var guid) && guid != Guid.Empty ? guid : null;
        if (userId == null && (string.IsNullOrEmpty(session) || session.Length > 256)) return;
        // Retain only the authenticated user ID, or a bounded in-memory anonymous key.
        var key = (userId, userId != null ? string.Empty : session!);
        lock (Gate)
        {
            if (Actors.TryGetValue(key, out var count)) Actors[key] = count + 1;
            else if (Actors.Count < ActorLimit) Actors[key] = 1;
        }
    }

    public ApiTrafficSnapshot Capture(int activeWssConnections)
    {
        lock (Gate)
        {
            var now = Stopwatch.GetTimestamp();
            var elapsed = Math.Max(1L, (long)Stopwatch.GetElapsedTime(LastSample, now).TotalMilliseconds);
            LastSample = now;
            var peak = Actors.Count == 0 ? default : Actors.MaxBy(x => x.Value);
            var actors = Actors.Count;
            Actors.Clear();
            var http = Interlocked.Exchange(ref Http, 0);
            var httpElapsed = Interlocked.Exchange(ref HttpElapsed, 0);
            return new ApiTrafficSnapshot(elapsed, http, Interlocked.Exchange(ref Wss, 0),
                Interlocked.Exchange(ref HttpFailures, 0), Interlocked.Exchange(ref HttpRejected, 0),
                Interlocked.Exchange(ref WssFailures, 0), Interlocked.Exchange(ref HttpRx, 0),
                Interlocked.Exchange(ref HttpTx, 0), Interlocked.Exchange(ref WssRx, 0),
                Interlocked.Exchange(ref WssTx, 0), Interlocked.Read(ref HttpTotal), Interlocked.Read(ref WssTotal),
                http == 0 ? 0 : httpElapsed / http, activeWssConnections, actors, peak.Value, peak.Key.User);
        }
    }
}
