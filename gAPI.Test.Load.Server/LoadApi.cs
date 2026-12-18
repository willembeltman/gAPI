using gAPI.Generated;
using gAPI.Test.Load.Public;

namespace gAPI.Test.Load.Server;

public sealed class LoadApi(IConfiguration configuration, IBusContext bus) : ILoadApi
{
    public Task<string> Probe(string runId, string payload, CancellationToken ct)
    {
        Validate(runId, payload);
        return bus.LoadBus.ToAny(TimeSpan.FromSeconds(5)).Echo(runId, payload, ct);
    }

    public Task<string> ProbeDirect(string runId, string payload, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Validate(runId, payload);
        return Task.FromResult("server:" + payload);
    }

    private void Validate(string runId, string payload)
    {
        if (configuration["LoadTest:RunId"] is not { Length: > 0 } expected ||
            !string.Equals(runId, expected, StringComparison.Ordinal) || payload.Length > 1024)
            throw new InvalidOperationException("Unknown load test run.");
    }
}
