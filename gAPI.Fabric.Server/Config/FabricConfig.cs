using gAPI.Core.Server.Dashboard;
using Microsoft.Extensions.Logging;

namespace gAPI.Fabric.Server.Config;

public class FabricConfig : IDashboardName
{
    public int? MaxPackageSize { get; set; }
    public int Port { get; set; } = 30494;
    public int BusPort { get; set; } = 30696;
    public string? PersistentBusDatabasePath { get; set; }
    public System.Net.IPAddress ListenAddress { get; set; } = System.Net.IPAddress.Any;
    public LogLevel LogLevel { get; set; }
    public double ApiWarningRequestsPerSecond { get; set; } = 1000;
    public double ApiAlarmRequestsPerSecond { get; set; } = 5000;
    public double ApiWarningActorPerSecond { get; set; } = 50;
    public double ApiAlarmActorPerSecond { get; set; } = 200;
    public double ApiWarningFailurePercent { get; set; } = 5;
    public double ApiAlarmFailurePercent { get; set; } = 20;

    public string DashboardName => $"Port {Port} / BusPort {BusPort} / BusPort {BusPort} / LogLevel {LogLevel}";
}