using gAPI.Core.Helpers;
using gAPI.Core.Ids;
using gAPI.Core.Server.Interfaces;
using gAPI.Generated;
using gAPI.Test.AutoBus.Shared;
using gAPI.Example.Shared.Private;
using Microsoft.AspNetCore.Http;
using System.Runtime.CompilerServices;

namespace gAPI.Test.AutoBus.Server;

public sealed class BusService(IBusContext busContext, IBusConnection connection) : IWssBus, IHostedBusService
{
    private ServiceSubscriptionId? subscription;
    private string received = "";
    public Task OnStartedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnStoppedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnSubscribedAsync(ServiceId serviceId, ServiceSubscriptionId serviceSubscriptionId, CancellationToken ct)
    {
        subscription = serviceSubscriptionId;
        Console.WriteLine("BUS READY");
        return Task.CompletedTask;
    }
    public Task OnUnsubscribedAsync(ServiceId serviceId, ServiceSubscriptionId serviceSubscriptionId, CancellationToken ct) => Task.CompletedTask;

    public void SendAndForget(string message, CancellationToken ct) => Volatile.Write(ref received, message);
    public Task Send(string message, CancellationToken ct) { Volatile.Write(ref received, message); return Task.CompletedTask; }
    public async Task SendWithList(IAsyncEnumerable<string> test, CancellationToken ct) => Volatile.Write(ref received, await Join(test, ct));
    public Task<string> GetReceived(CancellationToken ct) => Task.FromResult(Volatile.Read(ref received));
    public Task<ServiceSubscriptionId> GetSubscription(CancellationToken ct) => Task.FromResult(subscription ?? throw new InvalidOperationException("Not subscribed"));
    public Task<BusConnectionId> GetConnection(CancellationToken ct) => Task.FromResult(connection.BusConnectionId);
    public Task<string> InvokeTask(string name, CancellationToken ct) => Task.FromResult(name);
    public Task<string> InvokeTaskWithList(IAsyncEnumerable<string> list, CancellationToken ct) => Join(list, ct);
    public async IAsyncEnumerable<string> InvokeList(string name, [EnumeratorCancellation] CancellationToken ct)
    { yield return name; await Task.Yield(); yield return "2"; yield return "3"; }
    public IAsyncEnumerable<string> InvokeListWithList(IAsyncEnumerable<string> list, CancellationToken ct) => list;
    private static async Task<string> Join(IAsyncEnumerable<string> values, CancellationToken ct)
    { var result = new List<string>(); await foreach (var item in values.WithCancellation(ct)) result.Add(item); return string.Join(",", result); }
    public async Task StartServiceTests(SessionId sessionId, CancellationToken ct)
    { var reply = await busContext.TestClientBus.ToAny().Ping(sessionId.ToString(), ct); if (reply != sessionId.ToString()) throw new InvalidOperationException("Callback failed"); }
    public void Pong(string v) => Volatile.Write(ref received, v);
    public async Task DoPing() { if (await busContext.TestClientBus.ToAny().Ping("ping", CancellationToken.None) != "ping") throw new InvalidOperationException("Ping failed"); }
    public Task<Stream> OpenBinaryStream(bool holdOpen, CancellationToken ct) => Task.FromResult<Stream>(new BinaryReadStream(Produce(holdOpen, ct)));
    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> Produce(bool holdOpen, [EnumeratorCancellation] CancellationToken ct)
    { yield return new byte[] { 5, 0, 255, 17 }; if (holdOpen) await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
    public Task<Stream> EchoBinaryStream(Stream input, CancellationToken ct) => Task.FromResult(input);
    public Task<byte[]> EchoBinaryItem(string label, byte[] input, CancellationToken ct) => label == "bus" ? Task.FromResult(input) : throw new InvalidDataException("Incorrect label.");
    public async Task<byte[]> EchoFormFile(string label, IFormFile file, CancellationToken ct)
    { if (label != "bus") throw new InvalidDataException("Incorrect label."); await CheckFormFile(file, ct); using var output = new MemoryStream(); await file.CopyToAsync(output, ct); return output.ToArray(); }
    public Task<long> FormFileLength(IFormFile? file, CancellationToken ct) => Task.FromResult(file?.Length ?? -1);
    public Task CheckFormFile(IFormFile file, CancellationToken ct)
    { ct.ThrowIfCancellationRequested(); if (file.Name != "file" || file.FileName != "upload.bin" || file.ContentType != "application/octet-stream" || file.ContentDisposition != "form-data; name=file; filename=upload.bin" || file.Headers["X-Test"] != "bus") throw new InvalidDataException("Incorrect form file metadata."); return Task.CompletedTask; }
    public async IAsyncEnumerable<long> FormFileLengths(IFormFile? file, [EnumeratorCancellation] CancellationToken ct) { await Task.CompletedTask; ct.ThrowIfCancellationRequested(); yield return file?.Length ?? -1; }
    public IAsyncEnumerable<ReadOnlyMemory<byte>> EchoBinaryItems(IAsyncEnumerable<ReadOnlyMemory<byte>> input, CancellationToken ct) => input;
    public async IAsyncEnumerable<ReadOnlyMemory<byte>> VideoFeedTest([EnumeratorCancellation] CancellationToken ct)
    { while (!ct.IsCancellationRequested) { yield return new byte[256]; await Task.Yield(); } }
}

public sealed class BusMetadataService(BusService bus) : ITestBusMetadata, IHostedBusService
{
    public Task<string> GetReceived(CancellationToken ct) => bus.GetReceived(ct);
    public Task<ServiceSubscriptionId> GetSubscription(CancellationToken ct) => bus.GetSubscription(ct);
    public Task<BusConnectionId> GetConnection(CancellationToken ct) => bus.GetConnection(ct);
    public Task OnStartedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnStoppedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnSubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct) { Console.WriteLine("METADATA READY"); return Task.CompletedTask; }
    public Task OnUnsubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct) => Task.CompletedTask;
}

public sealed class PersistentTestBus : ITestPersistentBus, IHostedBusService
{
    private string delivered = "";
    private int attempts;

    public async Task Deliver(string value, CancellationToken ct)
    {
        var attempt = Interlocked.Increment(ref attempts);
        if (value == "retry" && attempt == 1)
            throw new InvalidOperationException("Simulated first attempt failure.");
        await Task.Delay(1500, ct);
        Volatile.Write(ref delivered, value);
    }
    public Task<string> GetDelivered(CancellationToken ct) => Task.FromResult(Volatile.Read(ref delivered));
    public Task<int> GetAttempts(CancellationToken ct) => Task.FromResult(Volatile.Read(ref attempts));
    public Task OnStartedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnStoppedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnSubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct)
    {
        Console.WriteLine("PERSISTENT READY");
        return Task.CompletedTask;
    }
    public Task OnUnsubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct) => Task.CompletedTask;
}

public sealed class PersistentTestMetadata(PersistentTestBus bus) : ITestPersistentMetadata, IHostedBusService
{
    public Task<string> GetDelivered(CancellationToken ct) => bus.GetDelivered(ct);
    public Task<int> GetAttempts(CancellationToken ct) => bus.GetAttempts(ct);
    public Task OnStartedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnStoppedAsync(ServiceId serviceId, CancellationToken ct) => Task.CompletedTask;
    public Task OnSubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct) => Task.CompletedTask;
    public Task OnUnsubscribedAsync(ServiceId serviceId, ServiceSubscriptionId subscriptionId, CancellationToken ct) => Task.CompletedTask;
}