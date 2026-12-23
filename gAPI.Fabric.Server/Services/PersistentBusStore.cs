using gAPI.Core.Server.Dtos;
using gAPI.Fabric.Server.Config;
using gAPI.Fabric.Server.Data;
using gAPI.Fabric.Server.Data.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using System.Threading.Channels;

namespace gAPI.Fabric.Server.Services;

/// <summary>Single local database writer. Acceptances are completed only after the transaction commits.</summary>
public sealed class PersistentBusStore(FabricConfig config, ILogger<PersistentBusStore> logger) : BackgroundService
{
    private readonly Channel<WriteOperation> Writes = Channel.CreateBounded<WriteOperation>(
        new BoundedChannelOptions(256) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private DbContextOptions<PersistentBusDbContext>? Options;

    private PersistentBusDbContext CreateContext() => new(Options ?? throw new InvalidOperationException("Persistent bus not initialized."));

    public override async Task StartAsync(CancellationToken ct)
    {
        var path = Path.GetFullPath(config.PersistentBusDatabasePath ?? Path.Combine("Data", $"fabric-bus-{config.BusPort}.sqlite"));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Options = new DbContextOptionsBuilder<PersistentBusDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder { DataSource = path }.ToString()).Options;
        await using var db = CreateContext();
        await db.Database.OpenConnectionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);
        await db.Database.ExecuteSqlRawAsync("PRAGMA synchronous=FULL;", ct);
        await db.Database.EnsureCreatedAsync(ct);
        await base.StartAsync(ct);
    }

    public Task EnqueueAsync(BusSendRequestDto request, CancellationToken ct)
    {
        var row = new PersistentBusMessage
        {
            RequestId = request.Routing.RequestId.Value,
            ServiceId = request.Routing.ServiceId.Value,
            Routing = JsonSerializer.Serialize(request.Routing),
            Payload = request.BinaryData.ReadOnlySpan.ToArray(),
            CreatedUtc = DateTime.UtcNow.Ticks,
            NextAttemptUtc = DateTime.UtcNow.Ticks
        };
        return WriteAsync(new(row, row.RequestId, null, new(TaskCreationOptions.RunContinuationsAsynchronously)), ct);
    }

    public Task CompleteAsync(string requestId, CancellationToken ct) =>
        WriteAsync(new(null, requestId, null, new(TaskCreationOptions.RunContinuationsAsynchronously)), ct);

    public Task RetryAsync(string requestId, long nextAttemptUtc, CancellationToken ct) =>
        WriteAsync(new(null, requestId, nextAttemptUtc, new(TaskCreationOptions.RunContinuationsAsynchronously)), ct);

    private async Task WriteAsync(WriteOperation operation, CancellationToken ct)
    {
        await Writes.Writer.WriteAsync(operation, ct);
        // Once accepted into the writer, caller cancellation cannot retract a committed message.
        await operation.Completion.Task.WaitAsync(ct);
    }

    public async Task<PersistentBusMessage[]> ReadReadyAsync(string[] services, CancellationToken ct)
    {
        if (services.Length == 0) return [];
        await using var db = CreateContext();
        var now = DateTime.UtcNow.Ticks;
        return await db.Messages.AsNoTracking().Where(x => services.Contains(x.ServiceId) && x.NextAttemptUtc <= now)
            .OrderBy(x => x.CreatedUtc).Take(32).ToArrayAsync(ct);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            while (await Writes.Reader.WaitToReadAsync(ct))
            {
                var batch = new List<WriteOperation>(128);
                while (batch.Count < 128 && Writes.Reader.TryRead(out var entry)) batch.Add(entry);
                try
                {
                    await using var db = CreateContext();
                    await db.Database.OpenConnectionAsync(ct);
                    await db.Database.ExecuteSqlRawAsync("PRAGMA synchronous=FULL;", ct);
                    await using var transaction = await db.Database.BeginTransactionAsync(ct);
                    foreach (var write in batch)
                    {
                        if (write.Message is { } row)
                        {
                            await db.Database.ExecuteSqlAsync(
                                $"INSERT INTO Messages (RequestId, ServiceId, Routing, Payload, CreatedUtc, NextAttemptUtc) VALUES ({row.RequestId}, {row.ServiceId}, {row.Routing}, {row.Payload}, {row.CreatedUtc}, {row.NextAttemptUtc}) ON CONFLICT(RequestId) DO NOTHING", ct);
                        }
                        else if (write.RetryUtc is long retry)
                            await db.Messages.Where(x => x.RequestId == write.RequestId).ExecuteUpdateAsync(setters => setters.SetProperty(x => x.NextAttemptUtc, retry), ct);
                        else
                            await db.Messages.Where(x => x.RequestId == write.RequestId).ExecuteDeleteAsync(ct);
                    }
                    await transaction.CommitAsync(ct);
                    foreach (var write in batch) write.Completion.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Persistent bus transaction failed");
                    foreach (var write in batch) write.Completion.TrySetException(ex);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            Writes.Writer.TryComplete();
            while (Writes.Reader.TryRead(out var remaining)) remaining.Completion.TrySetCanceled(ct);
        }
    }

    private sealed record WriteOperation(PersistentBusMessage? Message, string RequestId, long? RetryUtc, TaskCompletionSource<bool> Completion);
}
