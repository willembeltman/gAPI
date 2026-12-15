using gAPI.Core.Dtos;
using gAPI.Core.Helpers;
using gAPI.Core.Ids;
using gAPI.Fabric.Server.Interfaces;
using gAPI.Fabric.Server.Services;
using System.Collections.Concurrent;

namespace gAPI.Fabric.Server.Models;

public sealed class InvokeRequestState : IDisposable
{
    public required RoutingDto Routing { get; init; }
    public required IActor Actor { get; init; }
    public required FabricHost Caller { get; init; }
    public required ConcurrentDictionary<FabricConnectionId, FabricHost> Targets { get; init; }

    public ConcurrentDictionary<FabricConnectionId, InvokeRequestAckDto> ReadyTargets { get; } = [];
    public ConcurrentDictionary<FabricConnectionId, InvokeRequestDoneDto> CompletedTargets { get; } = [];
    public ConcurrentDictionary<StreamId, FabricHost> StreamRoutes { get; } = [];

    private int _cancelled;
    public bool Cancelled => Volatile.Read(ref _cancelled) != 0;

    private int _ready;
    private int _completed;

    private CancellationTokenSourceDispose? Timeout { get; set; }


    internal void RemoveHost(FabricHost host)
    {
        Targets.TryRemove(host.FabricConnectionId, out _);
        CompletedTargets.TryRemove(host.FabricConnectionId, out _);

        foreach (var target in StreamRoutes)
        {
            if (target.Value.FabricConnectionId == host.FabricConnectionId)
                StreamRoutes.TryRemove(target);
        }
    }

    public void Cancel()
    {
        Volatile.Write(ref _cancelled, 1);
    }

    public bool TryReady()
    {
        if (Interlocked.Exchange(ref _ready, 1) == 0)
        {
            return true;
        }

        return false;
    }

    public bool TryComplete()
    {
        if (Interlocked.Exchange(ref _completed, 1) == 0)
        {
            Dispose();
            return true;
        }

        return false;
    }

    public void StartTimeout(TimeSpan duration, Func<Task> onTimeout)
    {
        Timeout = new CancellationTokenSourceDispose(duration);
        Timeout.Register(onTimeout);
    }

    public void ResetTimeout()
    {
        Timeout?.Reset();
    }

    public void Dispose()
    {
        Timeout?.Dispose();
    }
}