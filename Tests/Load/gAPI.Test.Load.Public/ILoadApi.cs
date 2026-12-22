using gAPI.Core.Attributes;

namespace gAPI.Test.Load.Public;

[GenerateApi]
public interface ILoadApi
{
    [IsAuthorized]
    Task<string> Probe(string runId, string payload, CancellationToken ct);

    [IsAuthorized]
    Task<string> ProbeDirect(string runId, string payload, CancellationToken ct);

    [IsAuthorized]
    Task<string[]> ReadRecentActivity(string runId, CancellationToken ct);

    [IsAuthorized]
    Task AppendActivity(string runId, string payload, CancellationToken ct);

    [IsAuthorized]
    Task RegisterPushTarget(string runId, int index, CancellationToken ct);

    [IsAuthorized]
    Task<string> ProbeTimed(string runId, string payload, CancellationToken ct);

    [IsAuthorized]
    Task<string> ProbeDirectTimed(string runId, string payload, CancellationToken ct);
}
