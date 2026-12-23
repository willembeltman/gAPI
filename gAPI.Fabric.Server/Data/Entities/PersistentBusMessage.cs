namespace gAPI.Fabric.Server.Data.Entities;

public sealed class PersistentBusMessage
{
    public string RequestId { get; set; } = null!;
    public string ServiceId { get; set; } = null!;
    public string Routing { get; set; } = null!;
    public byte[] Payload { get; set; } = null!;
    public long CreatedUtc { get; set; }
    public long NextAttemptUtc { get; set; }
}
