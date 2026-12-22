namespace gAPI.Core.Server.Dashboard;

// A fixed-size sample; no payloads, token, IP or session strings cross Fabric.
public sealed record ApiTrafficSnapshot(
    long WindowMilliseconds,
    long HttpRequests,
    long WssCalls,
    long HttpFailures,
    long HttpRejected,
    long WssFailures,
    long HttpDeclaredReceivedBytes,
    long HttpDeclaredSentBytes,
    long WssReceivedBytes,
    long WssSentBytes,
    long HttpRequestsTotal,
    long WssCallsTotal,
    long HttpAverageMilliseconds,
    int ActiveWssConnections,
    int ActiveActors,
    long PeakActorCalls,
    Guid? PeakUserId)
{
    public double RequestsPerSecond => (HttpRequests + WssCalls) * 1000.0 / Math.Max(1, WindowMilliseconds);
    public double PeakActorPerSecond => PeakActorCalls * 1000.0 / Math.Max(1, WindowMilliseconds);
    public double FailurePercent => 100.0 * (HttpFailures + WssFailures) / Math.Max(1, HttpRequests + WssCalls);
    public double RejectedPercent => 100.0 * HttpRejected / Math.Max(1, HttpRequests);
}
