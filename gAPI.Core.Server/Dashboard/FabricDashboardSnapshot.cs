namespace gAPI.Core.Server.Dashboard;

/// <summary>
/// Immutable operational state that can be rendered by a console, HTTP API, or another UI.
/// </summary>
public sealed record FabricDashboardSnapshot(
    DateTimeOffset CapturedAt,
    IReadOnlyList<FabricConnectionSnapshot> Connections,
    IReadOnlyList<FabricServiceSnapshot> Services,
    IReadOnlyList<FabricTrafficAlert>? TrafficAlerts = null);

public sealed record FabricConnectionSnapshot(
    string ConnectionId,
    long SentBytesPerSecond,
    long ReceivedBytesPerSecond,
    int SentCount,
    int ReceivedCount,
    ApiTrafficStatus? ApiTraffic = null)
{
    public string? DisplayName { get; init; }
}

public sealed record FabricServiceSnapshot(
    string ServiceId,
    long SentBytesPerSecond,
    long ReceivedBytesPerSecond,
    int SentCount,
    int ReceivedCount,
    int SessionCount,
    int UserCount);
