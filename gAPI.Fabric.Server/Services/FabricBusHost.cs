using gAPI.Core.Dtos;
using gAPI.Core.Ids;
using gAPI.Core.Server.Dashboard;
using gAPI.Core.Server.Dtos;
using gAPI.Core.Server.Enums;
using gAPI.Core.Server.Fabric;
using gAPI.Fabric.Server.Collections;
using gAPI.Fabric.Server.Helpers;
using gAPI.Fabric.Server.Interfaces;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Threading.Channels;

namespace gAPI.Fabric.Server.Services;

public sealed class FabricBusHost : IActor
{
    private readonly FabricManager Manager;
    private readonly TcpClient TcpClient;
    private readonly NetworkStream Stream;
    private readonly Channel<SendQueueItem> SendQueue;
    private readonly CancellationTokenSource Cts;

    public FabricBusConnectionId FabricBusConnectionId { get; }
    public string? DisplayName { get; private set; }
    public ILogger<FabricBusHost> Logger { get; }
    public Stopwatch Stopwatch { get; } = Stopwatch.StartNew();

    private readonly ConcurrentQueue<(double time, long bytes)> SendBytesLogger = new();
    private readonly ConcurrentQueue<(double time, long bytes)> ReceivedBytesLogger = new();

    private (int count, long bytes) GetSpeed(ConcurrentQueue<(double time, long bytes)> queue)
    {
        var interval = 1.0;
        var now = Stopwatch.Elapsed.TotalSeconds;

        // Verwijder oude entries
        while (queue.TryPeek(out var entry) && entry.time < now - interval)
            queue.TryDequeue(out _);

        var bytes = 0L;
        var count = 0;
        foreach (var item in queue)
        {
            bytes += item.bytes;
            count++;
        }
        return new((int)(count / interval), (int)(bytes / interval));
    }
    public (int count, long bytes) GetSendBytesPerSecond() => GetSpeed(SendBytesLogger);
    public (int count, long bytes) GetReceiveBytesPerSecond() => GetSpeed(ReceivedBytesLogger);
    public void EnqueueSend(long size)
    {
        SendBytesLogger.Enqueue((Stopwatch.Elapsed.TotalSeconds, size));
    }
    public void EnqueueReceive(long size)
    {
        ReceivedBytesLogger.Enqueue((Stopwatch.Elapsed.TotalSeconds, size));
    }

    private FabricBusHostCollection BusConnections => Manager.AllBusConnections;

    public LogLevel MinimumLevel => Manager.Config.LogLevel;

    public FabricBusHost(
        ILoggerFactory loggerFactory,
        FabricManager manager,
        TcpClient tcpClient)
    {
        Manager = manager;
        TcpClient = tcpClient;
        Cts = new CancellationTokenSource();
        Stream = tcpClient.GetStream();
        SendQueue = Channel.CreateUnbounded<SendQueueItem>();
        FabricBusConnectionId = BusConnections.AddConnection(this);
        Logger = loggerFactory.CreateLogger<FabricBusHost>();
    }

    public void Start()
    {
        _ = Task.Run(ReceiveLoop);
        _ = Task.Run(SendLoop);
    }

    private async Task Send_SynchronizeFabricIds_ToApiAsync(SynchronizeBusFabricIdsDto message, IActor actor)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now}: Send_SynchronizeFabricIds_ToApiAsync({ids}, {actor})", DateTime.Now.ToString("HH:mm:ss.fff"), message, actor);
        await Enqueue(writer =>
        {
            BusFabricConverter.WriteHostToClientMessageType(writer, BusFabricHostToClientMessageEnum.SynchronizeFabricIds);
            writer.Write(message);
            // Legacy clients safely ignore this single byte (there is no payload).
            BusFabricConverter.WriteHostToClientMessageType(writer, BusFabricHostToClientMessageEnum.RequestConnectionDisplayName);
        }, actor);
    }

    public async Task Send_BusSubscribeAck_ToApiAsync(BusSubscribeAckDto message, IActor actor)
    {
        await Enqueue(writer =>
        {
            BusFabricConverter.WriteHostToClientMessageType(writer, BusFabricHostToClientMessageEnum.SubscribeAck);
            writer.Write(message);
        }, actor);
    }
    public async Task Send_BusUnsubscribeAck_ToApiAsync(BusUnsubscribeAckDto message, IActor actor)
    {
        await Enqueue(writer =>
        {
            BusFabricConverter.WriteHostToClientMessageType(writer, BusFabricHostToClientMessageEnum.UnsubscribeAck);
            writer.Write(message);
        }, actor);
    }

    public async Task Send_BusFireAndForget_ToApiAsync(BusSendRequestDto message, IActor actor)
    {
        await EnqueueAndWait(writer =>
        {
            BusFabricConverter.WriteHostToClientMessageType(writer, BusFabricHostToClientMessageEnum.BusFireAndForget);
            writer.Write(message);
        }, actor);
    }

    public async Task Send_BusSendRequest_ToApiAsync(BusSendRequestDto message, IActor actor)
    {
        await EnqueueAndWait(writer =>
        {
            BusFabricConverter.WriteHostToClientMessageType(writer, BusFabricHostToClientMessageEnum.BusSendRequest);
            writer.Write(message);
        }, actor);
    }
    public async Task Send_BusSendRequestCancelled_ToApiAsync(BusSendRequestCancelledDto message, IActor actor)
    {
        await Enqueue(writer =>
        {
            BusFabricConverter.WriteHostToClientMessageType(writer, BusFabricHostToClientMessageEnum.BusSendRequestCancelled);
            writer.Write(message);
        }, actor);
    }
    public async Task Send_BusSendRequestDone_ToApiAsync(BusSendRequestDoneDto message, IActor actor)
    {
        await Enqueue(writer =>
        {
            BusFabricConverter.WriteHostToClientMessageType(writer, BusFabricHostToClientMessageEnum.BusSendRequestDone);
            writer.Write(message);
        }, actor);
    }

    public async Task Send_BusInvokeRequest_ToApiAsync(BusInvokeRequestDto message, IActor actor)
    {
        await EnqueueAndWait(writer =>
        {
            BusFabricConverter.WriteHostToClientMessageType(writer, BusFabricHostToClientMessageEnum.BusInvokeRequest);
            writer.Write(message);
        }, actor);
    }
    public async Task Send_BusInvokeRequestCancelled_ToApiAsync(BusInvokeRequestCancelledDto message, IActor actor)
    {
        await Enqueue(writer =>
        {
            BusFabricConverter.WriteHostToClientMessageType(writer, BusFabricHostToClientMessageEnum.BusInvokeRequestCancelled);
            writer.Write(message);
        }, actor);
    }
    public async Task Send_BusInvokeRequestAck_ToApiAsync(BusInvokeRequestAckDto message, IActor actor)
    {
        await Enqueue(writer =>
        {
            BusFabricConverter.WriteHostToClientMessageType(writer, BusFabricHostToClientMessageEnum.BusInvokeRequestAck);
            writer.Write(message);
        }, actor);
    }
    public async Task Send_BusInvokeRequestDone_ToApiAsync(BusInvokeRequestDoneDto message, IActor actor)
    {
        await Enqueue(writer =>
        {
            BusFabricConverter.WriteHostToClientMessageType(writer, BusFabricHostToClientMessageEnum.BusInvokeRequestDone);
            writer.Write(message);
        }, actor);
    }

    public async Task Send_BusStreamingRequest_ToApiAsync(BusStreamingRequestDto message, IActor actor)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now}: Send_BusStreamingRequest_ToApiAsync({request}, {actor}", DateTime.Now.ToString("HH:mm:ss.fff"), message, actor);
        await Enqueue(writer =>
        {
            BusFabricConverter.WriteHostToClientMessageType(writer, BusFabricHostToClientMessageEnum.BusStreamingRequest);
            writer.Write(message);
        }, actor);
    }
    public async Task Send_BusStreamingResponse_ToApiAsync(BusStreamingResponseDto message, IActor actor)
    {
        if (Logger.IsEnabled(LogLevel.Trace))
            Logger.LogTrace("{now}: Send_BusStreamingResponse_ToApiAsync({response}, {actor}", DateTime.Now.ToString("HH:mm:ss.fff"), message, actor);
        await EnqueueAndWait(writer =>
        {
            BusFabricConverter.WriteHostToClientMessageType(writer, BusFabricHostToClientMessageEnum.BusStreamingResponse);
            writer.Write(message);
        }, actor);
    }


    private async Task SendLoop()
    {
        try
        {
            using var counter = new CountingDuplexStream(Stream);
            // Keep the frame-level flush, but don't flush a failed frame's
            // buffered tail again on Dispose. The host owns the socket.
            var writer = new BinaryWriter(new BufferedStream(counter, 16 * 1024));

            await Send_SynchronizeFabricIds_ToApiAsync(new SynchronizeBusFabricIdsDto(
                Manager.FabricManagerId,
                FabricBusConnectionId), Manager.System);

            var previous = counter.BytesWritten;
            await foreach (var item in SendQueue.Reader.ReadAllAsync(Cts.Token))
            {
                try
                {
                    item.write(writer);
                    writer.Flush();
                    item.Sent?.TrySetResult();
                }
                catch (Exception ex)
                {
                    item.Sent?.TrySetException(ex);
                    throw;
                }
                if (Cts.IsCancellationRequested) break;

                var size = counter.BytesWritten - previous;
                previous = counter.BytesWritten;
                item.actor.EnqueueSend(size);
                SendBytesLogger.Enqueue(new(Stopwatch.Elapsed.TotalSeconds, size));
            }
        }
        finally
        {
            SendQueue.Writer.TryComplete();
            while (SendQueue.Reader.TryRead(out var item))
                item.Sent?.TrySetCanceled();
            Dispose();
        }
    }
    private async Task Enqueue(Action<BinaryWriter> write, IActor actor)
    {
        await SendQueue.Writer.WriteAsync(new(write, actor));
    }
    private async Task EnqueueAndWait(Action<BinaryWriter> write, IActor actor)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await SendQueue.Writer.WriteAsync(new(write, actor, completion), Cts.Token);
        await completion.Task.WaitAsync(Cts.Token).ConfigureAwait(false);
    }

    private async Task ReceiveLoop()
    {
        Logger.LogInformation("FabricHost {FabricBusConnectionId} started", FabricBusConnectionId);

        try
        {
            // Count bytes consumed by the parser, not bytes read ahead from the socket.
            using var counter = new CountingDuplexStream(new BufferedStream(Stream, 16 * 1024));
            using var reader = new BinaryReader(counter);
            var previousBytesRead = counter.BytesRead;
            var ct = Cts.Token;
            while (!Cts.IsCancellationRequested)
            {
                var messageType = BusFabricConverter.ReadClientToHostMessageType(reader);
                if (Logger.IsEnabled(LogLevel.Trace))
                    Logger.LogTrace("{now}: ReceiveLoop({messageType})", DateTime.Now.ToString("HH:mm:ss.fff"), messageType);
                switch (messageType)
                {
                    case BusFabricClientToHostMessageEnum.ConnectionDisplayName:
                        DisplayName = FabricConnectionDisplayName.Read(reader);
                        break;

                    case BusFabricClientToHostMessageEnum.BusSubscribe:
                        {
                            var busSubscribe = reader.ReadBusSubscribeDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            _ = Task.Run(async () => {
                                try
                                {
                                    await Manager.Receive_BusSubscribe_FromApiAsync(this, busSubscribe, receiveSize, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_BusSubscribe_FromApiAsync");
                                }
                            }, ct);
                        }
                        break;
                    case BusFabricClientToHostMessageEnum.BusUnsubscribe:
                        {
                            var busUnsubscribe = reader.ReadBusUnsubscribeDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            _ = Task.Run(async () => {
                                try
                                {
                                    await Manager.Receive_BusUnsubscribe_FromApiAsync(this, busUnsubscribe, receiveSize, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_BusUnsubscribe_FromApiAsync");
                                }
                            }, ct);
                        }
                        break;
                    case BusFabricClientToHostMessageEnum.BusFireAndForget:
                        {
                            var busFireAndForget = reader.ReadBusSendRequestDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            _ = Task.Run(async () => {
                                using (busFireAndForget)
                                try
                                {
                                    await Manager.Receive_BusSendFireAndForget_FromApiAsync(this, busFireAndForget, receiveSize, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_BusSendFireAndForget_FromApiAsync");
                                }
                            }, ct);
                        }
                        break;
                    case BusFabricClientToHostMessageEnum.BusSendRequest:
                        {
                            var busSendRequest = reader.ReadBusSendRequestDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            _ = Task.Run(async () => {
                                using (busSendRequest)
                                try
                                {
                                    await Manager.Receive_BusSendRequest_FromApiAsync(this, busSendRequest, receiveSize, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_BusSendRequest_FromApiAsync");
                                }
                            }, ct);
                        }
                        break;
                    case BusFabricClientToHostMessageEnum.BusSendRequestCancelled:
                        {
                            var busSendRequestCancelled = reader.ReadBusSendRequestCancelledDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            _ = Task.Run(async () => {
                                try
                                {
                                    await Manager.Receive_BusSendRequestCancelled_FromApiAsync(this, busSendRequestCancelled, receiveSize, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_BusSendRequestCancelled_FromApiAsync");
                                }
                            }, ct);
                        }
                        break;
                    case BusFabricClientToHostMessageEnum.BusSendRequestDone:
                        {
                            var busSendRequestAck = reader.ReadBusSendRequestDoneDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            _ = Task.Run(async () => {
                                try
                                {
                                    await Manager.Receive_BusSendRequestDone_FromApiAsync(this, busSendRequestAck, receiveSize, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_BusSendRequestDone_FromApiAsync");
                                }
                            }, ct);
                        }
                        break;
                    case BusFabricClientToHostMessageEnum.BusInvokeRequest:
                        {
                            var busInvokeRequest = reader.ReadBusInvokeRequestDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            _ = Task.Run(async () => {
                                using (busInvokeRequest)
                                try
                                {
                                    await Manager.Receive_BusInvokeRequest_FromApiAsync(this, busInvokeRequest, receiveSize, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_BusInvokeRequest_FromApiAsync");
                                }
                            }, ct);
                        }
                        break;
                    case BusFabricClientToHostMessageEnum.BusInvokeRequestCancelled:
                        {
                            var busInvokeRequest = reader.ReadBusInvokeRequestCancelledDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            _ = Task.Run(async () => {
                                try
                                {
                                    await Manager.Receive_BusInvokeRequestCancelled_FromApiAsync(this, busInvokeRequest, receiveSize, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_BusInvokeRequestCancelled_FromApiAsync");
                                }
                            }, ct);
                        }
                        break;
                    case BusFabricClientToHostMessageEnum.BusInvokeRequestAck:
                        {
                            var busInvokeRequestAck = reader.ReadBusInvokeRequestAckDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            _ = Task.Run(async () => {
                                try
                                {
                                    await Manager.Receive_BusInvokeRequestAck_FromApiAsync(this, busInvokeRequestAck, receiveSize, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_BusInvokeRequestAck_FromApiAsync");
                                }
                            }, ct);
                        }
                        break;
                    case BusFabricClientToHostMessageEnum.BusInvokeRequestDone:
                        {
                            var busInvokeRequestDone = reader.ReadBusInvokeRequestDoneDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            _ = Task.Run(async () => {
                                try
                                {
                                    await Manager.Receive_BusInvokeRequestDone_FromApiAsync(this, busInvokeRequestDone, receiveSize, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_BusInvokeRequestDone_FromApiAsync");
                                }
                            }, ct);
                        }
                        break;
                    case BusFabricClientToHostMessageEnum.BusStreamingRequest:
                        {
                            var busStreamingRequest = reader.ReadBusStreamingRequestDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            _ = Task.Run(async () => {
                                try
                                {
                                    await Manager.Receive_BusStreamingRequest_FromApiAsync(this, busStreamingRequest, receiveSize, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_BusStreamingRequest_FromApiAsync");
                                }
                            }, ct);
                        }
                        break;
                    case BusFabricClientToHostMessageEnum.BusStreamingResponse:
                        {
                            var busStreamingResponse = reader.ReadBusStreamingResponseDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            _ = Task.Run(async () => {
                                using (busStreamingResponse)
                                try
                                {
                                    await Manager.Receive_BusStreamingResponse_FromApiAsync(this, busStreamingResponse, receiveSize, ct);
                                }
                                catch (Exception ex)
                                {
                                    Logger.LogError(ex, "Receive_BusStreamingResponse_FromApiAsync");
                                }
                            }, ct);
                        }
                        break;
                }

                var size2 = counter.BytesRead - previousBytesRead;
                previousBytesRead = counter.BytesRead;
                ReceivedBytesLogger.Enqueue(new(Stopwatch.Elapsed.TotalSeconds, size2));
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "FabricClient #{FabricBusConnectionId.Value}: receive loop failed.", FabricBusConnectionId.Value);
        }
        Dispose();

        Logger.LogInformation("FabricHost {FabricBusConnectionId} stopped", FabricBusConnectionId);
    }

    public void Dispose()
    {
        Cts.Dispose();
        Stream.Dispose();
        TcpClient.Dispose();
        Manager.Disconnected(this);
    }

}
