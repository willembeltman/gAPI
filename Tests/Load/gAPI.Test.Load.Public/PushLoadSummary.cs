namespace gAPI.Test.Load.Public;

public sealed record PushLoadSummary(int Warmed, double WarmupSeconds, long Completed, long Failed, double MeasuredSeconds,
    double P50Ms, double P95Ms, double P99Ms, Dictionary<string, long> Errors);
