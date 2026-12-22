namespace gAPI.Core.Server.Dashboard;

public enum ApiTrafficLevel { Waiting, Normal, Warning, Alarm, Stale }

public sealed record ApiTrafficStatus(ApiTrafficSnapshot Traffic, DateTimeOffset ReceivedAt, ApiTrafficLevel Level, string Reason);

public sealed record FabricTrafficAlert(long Sequence, DateTimeOffset At, string ConnectionId,
    string? Application, ApiTrafficLevel Level, string Reason, Guid? UserId);
