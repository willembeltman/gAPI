using gAPI.Core.Attributes;
namespace gAPI.Test.CameraContracts;

[GenerateBus]
public interface ICameraStorageBus
{
    Task Ping(CancellationToken ct);
    Task Write_ReadOnlyMemory(string path, long offset, ReadOnlyMemory<byte> chunk, CancellationToken ct);
}