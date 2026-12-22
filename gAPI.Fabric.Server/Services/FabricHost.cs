using gAPI.Core.Dtos;
using gAPI.Core.Ids;
using gAPI.Core.Server.Dashboard;
using gAPI.Core.Server.Enums;
using gAPI.Core.Server.Fabric;
using gAPI.Core.Server.Interfaces;
using gAPI.Fabric.Server.Collections;
using gAPI.Fabric.Server.Helpers;
using gAPI.Fabric.Server.Interfaces;
using gAPI.Fabric.Server.Monitoring;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Threading.Channels;

namespace gAPI.Fabric.Server.Services;

public sealed class FabricHost : IActor
{
    private readonly FabricManager Manager;
    private readonly TcpClient TcpClient;
    private readonly NetworkStream Stream;
    private readonly Channel<SendQueueItem> SendQueue;
    private readonly CancellationTokenSource Cts;

    public FabricConnectionId FabricConnectionId { get; }
    public string? DisplayName { get; private set; }
    private ApiTrafficStatus? LastApiTraffic;
    private int Disposed;
    public ApiTrafficStatus? GetApiTraffic(DateTimeOffset now) => Volatile.Read(ref LastApiTraffic) is { } sample ? ApiTrafficEvaluator.GetFreshStatus(sample, now) : null;
    public ILogger<FabricHost> Logger { get; }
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
        return new((int)(count / interval), (long)(bytes / interval));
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

    private FabricHostCollection Connections => Manager.AllConnections;


    public FabricHost(
        ILoggerFactory loggerFactory,
        FabricManager manager,
        TcpClient tcpClient)
    {
        Manager = manager;
        TcpClient = tcpClient;
        Cts = new CancellationTokenSource();
        Stream = tcpClient.GetStream();
        SendQueue = Channel.CreateUnbounded<SendQueueItem>();
        FabricConnectionId = Connections.AddConnection(this);
        Logger = loggerFactory.CreateLogger<FabricHost>();
    }

    public void Start()
    {
        var token = Cts.Token;
        _ = Task.Run(ReceiveLoop);
        _ = Task.Run(SendLoop);
        _ = Task.Run(() => PollApiTrafficAsync(token));
    }

    private async Task PollApiTrafficAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                var previous = Volatile.Read(ref LastApiTraffic);
                if (previous is { Level: not ApiTrafficLevel.Stale } && ApiTrafficEvaluator.GetFreshStatus(previous, DateTimeOffset.UtcNow) is { Level: ApiTrafficLevel.Stale } stale &&
                    ReferenceEquals(Interlocked.CompareExchange(ref LastApiTraffic, stale, previous), previous))
                    Manager.RecordTrafficAlert(this, stale with { ReceivedAt = DateTimeOffset.UtcNow });
                // The request is one byte and legacy peers ignore it. Wait for the writer before requesting again.
                await EnqueueAndWait(writer => FabricConverter.WriteHostToClientMessageType(writer, FabricHostToClientMessageEnum.RequestApiTrafficSnapshot), Manager.System);
            }
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { Logger.LogDebug(ex, "API telemetry polling stopped."); }
    }

    private void ReceiveApiTraffic(ApiTrafficSnapshot traffic)
    {
        var status = ApiTrafficEvaluator.Evaluate(traffic, DateTimeOffset.UtcNow, Manager.Config);
        var previous = Interlocked.Exchange(ref LastApiTraffic, status);
        if (status.Level is ApiTrafficLevel.Warning or ApiTrafficLevel.Alarm &&
            (previous == null || previous.Level != status.Level || previous.Reason != status.Reason ||
             previous.Traffic.PeakUserId != status.Traffic.PeakUserId))
            Manager.RecordTrafficAlert(this, status);
        else if (status.Level == ApiTrafficLevel.Normal && previous is { Level: not ApiTrafficLevel.Normal })
            Manager.RecordTrafficAlert(this, status);
    }

    public async Task Send_SubscribeAck_ToApiAsync(SubscribeAckDto message, IActor actor)
    {
        await Enqueue(writer =>
        {
            FabricConverter.WriteHostToClientMessageType(writer, FabricHostToClientMessageEnum.SubscribeAck);
            writer.Write(message);
        }, actor);
    }
    public async Task Send_UnsubscribeAck_ToApiAsync(UnsubscribeAckDto message, IActor actor)
    {
        await Enqueue(writer =>
        {
            FabricConverter.WriteHostToClientMessageType(writer, FabricHostToClientMessageEnum.UnsubscribeAck);
            writer.Write(message);
        }, actor);
    }

    public async Task Send_SendAndForgetRequest_ToApiAsync(SendRequestDto message, IActor actor)
    {
        await EnqueueAndWait(writer =>
        {
            FabricConverter.WriteHostToClientMessageType(writer, FabricHostToClientMessageEnum.FabricSendAndForgetRequest);
            writer.Write(message);
        }, actor);
    }

    public async Task Send_SendRequest_ToApiAsync(SendRequestDto message, IActor actor)
    {
        await EnqueueAndWait(writer =>
        {
            FabricConverter.WriteHostToClientMessageType(writer, FabricHostToClientMessageEnum.FabricSendRequest);
            writer.Write(message);
        }, actor);
    }
    public async Task Send_SendRequestCancelled_ToApiAsync(SendRequestCancelledDto message, IActor actor)
    {
        await Enqueue(writer =>
        {
            FabricConverter.WriteHostToClientMessageType(writer, FabricHostToClientMessageEnum.FabricSendRequestCancelled);
            writer.Write(message);
        }, actor);
    }
    public async Task Send_SendRequestDone_ToApiAsync(SendRequestDoneDto message, IActor actor)
    {
        await Enqueue(writer =>
        {
            FabricConverter.WriteHostToClientMessageType(writer, FabricHostToClientMessageEnum.SendRequestDone);
            writer.Write(message);
        }, actor);
    }

    public async Task Send_InvokeRequest_ToApiAsync(InvokeRequestDto message, IActor actor)
    {
        await EnqueueAndWait(writer =>
        {
            FabricConverter.WriteHostToClientMessageType(writer, FabricHostToClientMessageEnum.FabricInvokeRequest);
            writer.Write(message);
        }, actor);
    }
    public async Task Send_InvokeRequestCancelled_ToApiAsync(InvokeRequestCancelledDto message, IActor actor)
    {
        await Enqueue(writer =>
        {
            FabricConverter.WriteHostToClientMessageType(writer, FabricHostToClientMessageEnum.FabricInvokeRequestCancelled);
            writer.Write(message);
        }, actor);
    }
    public async Task Send_InvokeRequestAck_ToApiAsync(InvokeRequestAckDto message, IActor actor)
    {
        await Enqueue(writer =>
        {
            FabricConverter.WriteHostToClientMessageType(writer, FabricHostToClientMessageEnum.InvokeRequestAck);
            writer.Write(message);
        }, actor);
    }
    public async Task Send_InvokeRequestDone_ToApiAsync(InvokeRequestDoneDto message, IActor actor)
    {
        await Enqueue(writer =>
        {
            FabricConverter.WriteHostToClientMessageType(writer, FabricHostToClientMessageEnum.InvokeRequestDone);
            writer.Write(message);
        }, actor);
    }

    public async Task Send_StreamingResponse_ToApiAsync(StreamingResponseDto message, IActor actor)
    {
        await EnqueueAndWait(writer =>
        {
            FabricConverter.WriteHostToClientMessageType(writer, FabricHostToClientMessageEnum.StreamingResponse);
            writer.Write(message);
        }, actor);
    }
    public async Task Send_StreamingRequest_ToApiAsync(StreamingRequestDto message, IActor actor)
    {
        await Enqueue(writer =>
        {
            FabricConverter.WriteHostToClientMessageType(writer, FabricHostToClientMessageEnum.StreamingRequest);
            writer.Write(message);
        }, actor);
    }


    public async Task Send_GetSessionCookieDataResponse_ToApiAsync(SendGetSessionCookieDataResponseDto message, IActor actor)
    {
        await Enqueue(writer =>
        {
            FabricConverter.WriteHostToClientMessageType(writer, FabricHostToClientMessageEnum.GetSessionCookieDataResponse);
            writer.Write(message);
        }, actor);
    }
    private async Task Send_SynchronizeFabricIds_ToApiAsync(SynchronizeFabricIdsDto message, IActor actor)
    {
        await Enqueue(writer =>
        {
            FabricConverter.WriteHostToClientMessageType(writer, FabricHostToClientMessageEnum.SynchronizeFabricIds);
            writer.Write(message);
            // Legacy clients safely ignore this single byte (there is no payload).
            FabricConverter.WriteHostToClientMessageType(writer, FabricHostToClientMessageEnum.RequestConnectionDisplayName);
        }, actor);
    }

    private async Task SendLoop()
    {
        try
        {
            using var counter = new CountingDuplexStream(Stream);
            // Flush each frame in the send loop; the host closes the socket on failure.
            var writer = new BinaryWriter(new BufferedStream(counter, 16 * 1024));

            await Send_SynchronizeFabricIds_ToApiAsync(new SynchronizeFabricIdsDto(
                Manager.FabricManagerId,
                FabricConnectionId), Manager.System);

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
        catch (Exception ex)
        {
            Logger.LogError(ex, "SendLoop");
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
        Logger.LogInformation("FabricHost {FabricConnectionId} started", FabricConnectionId);

        try
        {
            using var counter = new CountingDuplexStream(Stream);
            using var reader = new BinaryReader(counter);
            var previousBytesRead = counter.BytesRead;
            while (!Cts.IsCancellationRequested)
            {
                var messageType = FabricConverter.ReadClientToHostMessageType(reader);
                //if (Logger.IsEnabled(LogLevel.Trace))
                //    Logger.LogTrace("{now}: ReceiveLoop({messageType})", DateTime.Now.ToString("HH:mm:ss.fff"), messageType);
                switch (messageType)
                {
                    case FabricClientToHostMessageEnum.ApiTrafficSnapshot:
                        ReceiveApiTraffic(ApiTrafficSnapshotWire.Read(reader));
                        break;

                    case FabricClientToHostMessageEnum.ConnectionDisplayName:
                        DisplayName = FabricConnectionDisplayName.Read(reader);
                        break;

                    case FabricClientToHostMessageEnum.Subscribe:
                        {
                            var subscribe = reader.ReadSubscribeDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            await Manager.Receive_Subscribe_FromApiAsync(this, subscribe, receiveSize, Cts.Token);
                        }
                        break;
                    case FabricClientToHostMessageEnum.Unsubscribe:
                        {
                            var unsubscribe = reader.ReadUnsubscribeDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            await Manager.Receive_Unsubscribe_FromApiAsync(this, unsubscribe, receiveSize, Cts.Token);
                        }
                        break;

                    case FabricClientToHostMessageEnum.SendAndForgetRequest:
                        {
                            using var sendRequest = reader.ReadSendRequestDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            await Manager.Receive_SendAndForgetRequest_FromApiAsync(this, sendRequest, receiveSize, Cts.Token);
                        }
                        break;

                    case FabricClientToHostMessageEnum.SendRequest:
                        {
                            using var sendRequest = reader.ReadSendRequestDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            await Manager.Receive_SendRequest_FromApiAsync(this, sendRequest, receiveSize, Cts.Token);
                        }
                        break;
                    case FabricClientToHostMessageEnum.SendRequestCancelled:
                        {
                            var sendRequestCancelled = reader.ReadSendRequestCancelledDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            await Manager.Receive_SendRequestCancelled_FromApiAsync(this, sendRequestCancelled, receiveSize, Cts.Token);
                        }
                        break;
                    case FabricClientToHostMessageEnum.SendRequestDone:
                        {
                            var done = reader.ReadSendRequestDoneDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            await Manager.Receive_SendRequestDone_FromApiAsync(this, done, receiveSize, Cts.Token);
                        }
                        break;
                    case FabricClientToHostMessageEnum.InvokeRequest:
                        {
                            using var invokeRequest = reader.ReadInvokeRequestDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            await Manager.Receive_InvokeRequest_FromApiAsync(this, invokeRequest, receiveSize, Cts.Token);
                        }
                        break;
                    case FabricClientToHostMessageEnum.InvokeRequestCancelled:
                        {
                            var invokeRequestCancelled = reader.ReadInvokeRequestCancelledDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            await Manager.Receive_InvokeRequestCancelled_FromApiAsync(this, invokeRequestCancelled, receiveSize, Cts.Token);
                        }
                        break;
                    case FabricClientToHostMessageEnum.InvokeRequestAck:
                        {
                            var invokeResponseDone = reader.ReadInvokeRequestAckDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            await Manager.Receive_InvokeRequestAck_FromApiAsync(this, invokeResponseDone, receiveSize, Cts.Token);
                        }
                        break;
                    case FabricClientToHostMessageEnum.InvokeRequestDone:
                        {
                            var invokeResponseDone = reader.ReadInvokeRequestDoneDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            await Manager.Receive_InvokeRequestDone_FromApiAsync(this, invokeResponseDone, receiveSize, Cts.Token);
                        }
                        break;
                    //case FabricClientToHostMessageEnum.StreamingRequest:
                    //    {
                    //        var streamingRequest = reader.ReadStreamingRequestDto();
                    //        var receiveSize = counter.BytesRead - previousBytesRead;
                    //        await Manager.Receive_StreamingRequest_FromApiAsync(this, streamingRequest, receiveSize, Cts.Token);
                    //    }
                    //    break;
                    case FabricClientToHostMessageEnum.StreamingResponse:
                        {
                            using var streamingResponse = reader.ReadStreamingResponseDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            await Manager.Receive_StreamingResponse_FromApiAsync(this, streamingResponse, receiveSize, Cts.Token);
                        }
                        break;
                    case FabricClientToHostMessageEnum.StreamingRequest:
                        {
                            var streamingRequest = reader.ReadStreamingRequestDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            await Manager.Receive_StreamingRequest_FromApiAsync(this, streamingRequest, receiveSize, Cts.Token);
                        }
                        break;
                    //case FabricClientToHostMessageEnum.StreamingResponse:
                    //    {
                    //        var streamingRequest = reader.ReadStreamingResponseDto();
                    //        var receiveSize = counter.BytesRead - previousBytesRead;
                    //        await Manager.Receive_StreamingResponse_FromApiAsync(this, streamingRequest, receiveSize, Cts.Token);
                    //    }
                    //    break;
                    case FabricClientToHostMessageEnum.UpdateSession:
                        {
                            var updateSession = reader.ReadUpdateSessionDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            await Manager.Receive_UpdateSession_FromApiAsync(this, updateSession, receiveSize, Cts.Token);
                        }
                        break;
                    case FabricClientToHostMessageEnum.ClearSession:
                        {
                            var clearSession = reader.ReadSendClearSessionDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            await Manager.Receive_ClearSession_FromApiAsync(this, clearSession, receiveSize, Cts.Token);
                        }
                        break;
                    case FabricClientToHostMessageEnum.GetSessionCookieData:
                        {
                            var getSessionCookieData = reader.ReadSendGetSessionCookieDataDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                            var receiveSize = counter.BytesRead - previousBytesRead;
                            await Manager.Receive_GetSessionCookieData_FromApiAsync(this, getSessionCookieData, receiveSize, Cts.Token);
                        }
                        break;
                    //case FabricClientToHostMessageEnum.Log:
                    //    {
                    //        var log = reader.ReadLogDto(Manager.Config.MaxPackageSize ?? 512 * 1024);
                    //        var receiveSize = counter.BytesRead - previousBytesRead;
                    //        await Manager.Receive_Log_FromApiAsync(this, log, receiveSize, Cts.Token);
                    //    }
                    //    break;

                }

                var size2 = counter.BytesRead - previousBytesRead;
                previousBytesRead = counter.BytesRead;
                ReceivedBytesLogger.Enqueue(new(Stopwatch.Elapsed.TotalSeconds, size2));
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "FabricClient #{FabricConnectionId.Value}: receive loop failed.", FabricConnectionId.Value);
        }
        finally
        {
            Dispose();
            Logger.LogError("FabricHost {FabricConnectionId} stopped", FabricConnectionId);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref Disposed, 1) != 0) return;
        Cts.Cancel();
        Cts.Dispose();
        Stream.Dispose();
        TcpClient.Dispose();
        Manager.Disconnected(this);
    }

}
