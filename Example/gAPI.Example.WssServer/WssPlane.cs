using gAPI.Core.Ids;
using gAPI.Core.Server.Interfaces;
using gAPI.Generated;
using gAPI.Example.Shared.Private;
using Microsoft.AspNetCore.Http;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace gAPI.Example.WssServer.Server;

public class WssBus(
    ILoggerFactory loggerFactory,
    IClientContext clientContext,
    IBusContext busContext)
    : IWssBus
    , IHostedBusService
{
    private readonly ILogger Logger = loggerFactory.CreateLogger<WssBus>();
    private TaskCompletionSource<string>? PongResult;

    public async Task OnStartedAsync(ServiceId serviceId, CancellationToken ct)
    {
    }
    public async Task OnStoppedAsync(ServiceId serviceId, CancellationToken ct)
    {
    }

    public async Task OnSubscribedAsync(ServiceId serviceId, ServiceSubscriptionId serviceSubscriptionId, CancellationToken ct)
    {
    }
    public async Task OnUnsubscribedAsync(ServiceId serviceId, ServiceSubscriptionId serviceSubscriptionId, CancellationToken ct)
    {
    }

    public async IAsyncEnumerable<ReadOnlyMemory<byte>> VideoFeedTest([EnumeratorCancellation] CancellationToken ct)
    {
        try
        {
            byte[] buffer = new byte[256];
            while (ct.IsCancellationRequested == false)
            {
                yield return new ReadOnlyMemory<byte>(buffer);
            }
        }
        finally
        {
            await Task.Delay(TimeSpan.FromSeconds(10));
        }
    }

    public Task<Stream> EchoBinaryStream(Stream input, CancellationToken ct) => Task.FromResult(input);

    public Task<byte[]> EchoBinaryItem(string label, byte[] input, CancellationToken ct) =>
        label == "bus" ? Task.FromResult(input) : throw new InvalidDataException("Incorrect label.");

    public async Task<byte[]> EchoFormFile(string label, IFormFile file, CancellationToken ct)
    {
        if (label != "bus")
            throw new InvalidDataException("Incorrect label.");
        await CheckFormFile(file, ct);
        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        return buffer.ToArray();
    }

    public Task<long> FormFileLength(IFormFile? file, CancellationToken ct) => Task.FromResult(file?.Length ?? -1);

    public Task CheckFormFile(IFormFile file, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (file.Name != "file" || file.FileName != "upload.bin" || file.ContentType != "application/octet-stream"
            || file.ContentDisposition != "form-data; name=file; filename=upload.bin" || file.Headers["X-Test"] != "bus")
            throw new InvalidDataException("Incorrect form file metadata.");
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<long> FormFileLengths(IFormFile? file, [EnumeratorCancellation] CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await Task.CompletedTask;
        yield return file?.Length ?? -1;
    }

    public IAsyncEnumerable<ReadOnlyMemory<byte>> EchoBinaryItems(IAsyncEnumerable<ReadOnlyMemory<byte>> input, CancellationToken ct) => input;

    public Task<Stream> OpenBinaryStream(bool holdOpen, CancellationToken ct) =>
        Task.FromResult<Stream>(new gAPI.Core.Helpers.BinaryReadStream(Produce(holdOpen, ct)));

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> Produce(
        bool holdOpen, [EnumeratorCancellation] CancellationToken ct)
    {
        yield return new byte[] { 5, 0, 255, 17 };
        if (holdOpen)
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
    }

    public async Task DoPing()
    {
        for (var y = 0; y < 50; y++)
        {
            var sw2 = Stopwatch.StartNew();

            PongResult = new TaskCompletionSource<string>();

            busContext.Bus1.ToAny().Ping("hoi, dit is een lange zin. of zo.");

            var str = await PongResult.Task.WaitAsync(CancellationToken.None);

            Logger.LogInformation($"mainBus => Bus1 - PINGPONG: {sw2.Elapsed.TotalMilliseconds:F3}ms");
        }
    }
    public void Pong(string v)
    {
        PongResult?.SetResult(v);
    }

    public async Task StartServiceTests(SessionId sessionId, CancellationToken ct)
    {
        try
        {
            async IAsyncEnumerable<string> MyList()
            {
                yield return "1";
                Logger.LogInformation($"MyList - 1");
                yield return "2";
                Logger.LogInformation($"MyList - 2");
                yield return "3";
                Logger.LogInformation($"MyList - 3");
            }

            var sw = Stopwatch.StartNew();

            clientContext.WssHub.ToSession(sessionId).SendAndForget("hoi", ct);
            Logger.LogInformation($"MainHub.SendAndForget - {sw.ElapsedMilliseconds}ms");

            await clientContext.WssHub.ToSession(sessionId).Send("hoi", ct);
            Logger.LogInformation($"MainHub.Send - {sw.ElapsedMilliseconds}ms");

            var result = string.Empty;
            await foreach (var item in clientContext.WssHub.ToSession(sessionId).InvokeList("hoi", ct))
            {
                result = item;
                Logger.LogInformation($"MainHub.InvokeList - {item} - {sw.ElapsedMilliseconds}ms");
            }

            await foreach (var item in clientContext.WssHub.ToSession(sessionId).InvokeListWithList(MyList(), ct))
            {
                result = item;
                Logger.LogInformation($"MainHub.InvokeListWithList - {item} - {sw.ElapsedMilliseconds}ms");
            }

            Logger.LogInformation($"MainService ALL TESTS DONE - {sw.ElapsedMilliseconds}ms");
        }
        catch //(Exception ex)
        {
            throw;
        }
    }

    public async void SendAndForget(string message, CancellationToken ct)
    {
    }
    public async Task Send(string message, CancellationToken ct)
    {
    }
    public async Task SendWithList(IAsyncEnumerable<string> list, CancellationToken ct)
    {
        var result = string.Empty;
        await foreach (var item in list)
        {
            result = item;
        }
    }
    public async Task<string> InvokeTask(string name, CancellationToken ct)
    {
        return "Hoi terug";
    }
    public async Task<string> InvokeTaskWithList(IAsyncEnumerable<string> list, CancellationToken ct)
    {
        var result = string.Empty;
        await foreach (var item in list)
        {
            result = item;
        }
        return "Hoi terug";
    }
    public async IAsyncEnumerable<string> InvokeList(string name, [EnumeratorCancellation] CancellationToken ct)
    {
        yield return "1";
        yield return "2";
        yield return "3";
    }
    public async IAsyncEnumerable<string> InvokeListWithList(IAsyncEnumerable<string> list, [EnumeratorCancellation] CancellationToken ct)
    {
        var result = string.Empty;
        await foreach (var item in list)
        {
            result = item;
        }

        yield return "1";
        yield return "2";
        yield return "3";
    }
}
