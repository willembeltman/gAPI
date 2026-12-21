using System.Diagnostics;
using System.Globalization;
using gAPI.Generated;
using gAPI.Test.Load.Public;

namespace gAPI.Test.Load.Server;

public sealed class LoadApi(IConfiguration configuration, IBusContext bus,
    IAuthenticationService authentication, IServiceProvider services, PushBenchmark push) : ILoadApi
{
    public Task<string> Probe(string runId, string payload, CancellationToken ct)
    {
        Validate(runId, payload);
        return bus.LoadBus.ToAny(TimeSpan.FromSeconds(5)).Echo(runId, payload, ct);
    }

    public Task<string> ProbeDirect(string runId, string payload, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Validate(runId, payload);
        return Task.FromResult("server:" + payload);
    }

    public Task<string[]> ReadRecentActivity(string runId, CancellationToken ct)
    {
        Validate(runId, "");
        return services.GetRequiredService<WorkloadStore>().ReadAsync(UserId(), ct);
    }

    public Task AppendActivity(string runId, string payload, CancellationToken ct)
    {
        Validate(runId, payload);
        return services.GetRequiredService<WorkloadStore>().WriteAsync(UserId(), payload, ct);
    }

    private string UserId() => authentication.UserId?.Value
        ?? throw new InvalidOperationException("No authenticated user ID.");

    public async Task<string> ProbeTimed(string runId, string payload, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        Validate(runId, payload);
        var worker = bus.LoadBus.ToAny(TimeSpan.FromSeconds(5));
        var busStarted = Stopwatch.GetTimestamp();
        var reply = await worker.EchoTimed(runId, payload, ct);
        var busCompleted = Stopwatch.GetTimestamp();
        var workerTicks = long.Parse(reply.AsSpan(0, 16), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        var echo = reply[17..];
        return FormatTimedReply(echo, Stopwatch.GetElapsedTime(started).Ticks,
            Stopwatch.GetElapsedTime(busStarted, busCompleted).Ticks, workerTicks);
    }

    public Task<string> ProbeDirectTimed(string runId, string payload, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        ct.ThrowIfCancellationRequested();
        Validate(runId, payload);
        var echo = "server:" + payload;
        return Task.FromResult(FormatTimedReply(echo, Stopwatch.GetElapsedTime(started).Ticks, 0, 0));
    }

    // Fixed-width timings keep the direct and Fabric responses the same size.
    private static string FormatTimedReply(string echo, long server, long bus, long worker) =>
        FormattableString.Invariant($"{server:X16}:{bus:X16}:{worker:X16}:{echo}");

    public Task RegisterPushTarget(string runId, int index, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Validate(runId, "");
        if (authentication.UserId is null)
            throw new InvalidOperationException("Push targets must be authenticated test sessions.");
        push.Add(index, authentication.SessionId);
        return Task.CompletedTask;
    }

    private void Validate(string runId, string payload)
    {
        if (configuration["LoadTest:RunId"] is not { Length: > 0 } expected ||
            !string.Equals(runId, expected, StringComparison.Ordinal) || payload.Length > 1024)
            throw new InvalidOperationException("Unknown load test run.");
    }
}
