using gAPI.Core.Attributes;

namespace gAPI.Test.Load.Private;

[GenerateBus]
public interface ILoadBus
{
    Task<string> Echo(string runId, string payload, CancellationToken ct);
    Task<string> EchoTimed(string runId, string payload, CancellationToken ct);
}
