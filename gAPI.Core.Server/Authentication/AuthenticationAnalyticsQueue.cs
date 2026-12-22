using System.Threading.Channels;
using gAPI.Core.Server.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace gAPI.Core.Server.Authentication;

/// <summary>Buffers metadata only and persists aggregated UTC-hour request counts.</summary>
public sealed class AuthenticationAnalyticsQueue<TUser>(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    AuthenticationLookupCache<TUser> cache,
    ILogger<AuthenticationAnalyticsQueue<TUser>> logger) : IHostedService
    where TUser : AuthUser
{
    private readonly Channel<AuditEvent> Events = Channel.CreateBounded<AuditEvent>(new BoundedChannelOptions(16384)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait
    });
    private readonly CancellationTokenSource Shutdown = new();
    private Task? Worker;

    internal ValueTask EnqueueAsync(AuthenticationRouteKey key, DateTimeOffset date, CancellationToken ct, string? method = null)
    {
        var utc = date.ToUniversalTime();
        var hour = new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
        return Events.Writer.WriteAsync(new AuditEvent(key, hour, method), ct);
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Worker = RunAsync(Shutdown.Token);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Events.Writer.TryComplete();
        using var registration = cancellationToken.Register(Shutdown.Cancel);
        if (Worker != null)
            await Worker.WaitAsync(cancellationToken);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            while (await Events.Reader.WaitToReadAsync(ct))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
                var counts = new Dictionary<AuditEvent, int>();
                for (var i = 0; i < 4096 && Events.Reader.TryRead(out var entry); i++)
                    counts[entry] = counts.GetValueOrDefault(entry) + 1;

                foreach (var (entry, count) in counts)
                {
                    try
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        timeout.CancelAfter(TimeSpan.FromSeconds(30));
                        await using var scope = scopeFactory.CreateAsyncScope();
                        var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AuthenticationDbContext<TUser>>>();
                        var store = new AuthenticationStateFactory<TUser>(dbFactory, timeProvider, -1, -72, false, cache);
                        await store.RecordBatchAsync(entry.Key, entry.Hour, count, timeout.Token, entry.Method);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        // Do not retry an uncertain database commit (that could double-count).
                        logger.LogError(ex, "Unable to persist {Count} authentication analytics requests.", count);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Host shutdown deadline.
        }
    }

    private readonly record struct AuditEvent(AuthenticationRouteKey Key, DateTimeOffset Hour, string? Method);
}
