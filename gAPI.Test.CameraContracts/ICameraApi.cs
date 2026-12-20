using gAPI.Core.Attributes;
namespace gAPI.Test.CameraContracts;

[GenerateApi]
public interface ICameraApi
{
    Task StartFeed(CancellationToken ct);
}
