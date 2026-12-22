namespace gAPI.Test.CameraClient;

public sealed class ClientState
{
    public int Frames { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FirstAt { get; set; }
    public DateTimeOffset? SecondAt { get; set; }
    public DateTimeOffset? CanceledAt { get; set; }
    public string? CallError { get; set; }
}
