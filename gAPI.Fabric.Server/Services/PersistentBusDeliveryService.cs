using gAPI.Core.Helpers;
using gAPI.Core.Server.Dtos;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace gAPI.Fabric.Server.Services;

public sealed class PersistentBusDeliveryService(FabricManager manager, PersistentBusStore store, ILogger<PersistentBusDeliveryService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var activeServices = manager.Services.Where(x => !x.BusConnections.IsEmpty).Select(x => x.Id.Value).ToArray();
                var ready = await store.ReadReadyAsync(activeServices, ct);
                if (ready.Length == 0)
                {
                    await Task.Delay(250, ct);
                    continue;
                }

                await Parallel.ForEachAsync(ready, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 16 }, async (row, token) =>
                {
                    try
                    {
                        var routing = JsonSerializer.Deserialize<BusRoutingDto>(row.Routing) ?? throw new InvalidDataException("Invalid stored routing.");
                        using var request = new BusSendRequestDto(routing, PooledBuffer.Wrap(row.Payload));
                        if (await manager.DeliverPersistentAsync(request, token))
                        {
                            await store.CompleteAsync(row.RequestId, token);
                            return;
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Persistent bus delivery failed for {RequestId}", row.RequestId);
                    }
                    await store.RetryAsync(row.RequestId, DateTime.UtcNow.AddSeconds(5).Ticks, token);
                });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Persistent bus delivery loop failed");
                await Task.Delay(1000, ct);
            }
        }
    }
}
