using gAPI.Core.Server.Dashboard;
using gAPI.Fabric.Server.Config;

namespace gAPI.Fabric.Server.Monitoring;

public static class ApiTrafficEvaluator
{
    public static ApiTrafficStatus Evaluate(ApiTrafficSnapshot traffic, DateTimeOffset receivedAt, FabricConfig config)
    {
        var level = ApiTrafficLevel.Normal;
        var reasons = new List<string>();
        void Check(double value, double warning, double alarm, string reason)
        {
            if (value >= alarm && alarm > 0) { level = ApiTrafficLevel.Alarm; reasons.Add(reason); }
            else if (value >= warning && warning > 0) { if (level != ApiTrafficLevel.Alarm) level = ApiTrafficLevel.Warning; reasons.Add(reason); }
        }
        Check(traffic.RequestsPerSecond, config.ApiWarningRequestsPerSecond, config.ApiAlarmRequestsPerSecond, "High API traffic");
        Check(traffic.PeakActorPerSecond, config.ApiWarningActorPerSecond, config.ApiAlarmActorPerSecond, "High single actor traffic");
        // Avoid alarms based on a single failed request in an otherwise idle interval.
        if (traffic.HttpRequests + traffic.WssCalls >= 10)
            Check(traffic.FailurePercent, config.ApiWarningFailurePercent, config.ApiAlarmFailurePercent, "High failure rate");
        if (traffic.HttpRequests >= 10)
            Check(traffic.RejectedPercent, config.ApiWarningFailurePercent, config.ApiAlarmFailurePercent, "High rejected request rate");
        return new ApiTrafficStatus(traffic, receivedAt, level, reasons.Count == 0 ? "Normal" : string.Join("; ", reasons));
    }

    public static ApiTrafficStatus GetFreshStatus(ApiTrafficStatus status, DateTimeOffset now)
        => now - status.ReceivedAt > TimeSpan.FromSeconds(15)
            ? status with { Level = ApiTrafficLevel.Stale, Reason = "No recent API sample" }
            : status;
}
