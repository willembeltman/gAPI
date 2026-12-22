using gAPI.Core.Attributes;
namespace gAPI.Test.CameraContracts;

[GenerateHub]
public interface ICameraHub
{
    IAsyncEnumerable<ReadOnlyMemory<byte>> GetCameraFeed(CancellationToken ct);
}
