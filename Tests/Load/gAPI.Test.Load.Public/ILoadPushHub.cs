using gAPI.Core.Attributes;

namespace gAPI.Test.Load.Public;

[GenerateHub]
public interface ILoadPushHub
{
    IAsyncEnumerable<string> EchoPush(string payload, CancellationToken ct);
}
