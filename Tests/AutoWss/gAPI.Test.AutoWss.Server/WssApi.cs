using Microsoft.AspNetCore.Http;
using System.Runtime.CompilerServices;
using gAPI.Test.AutoWss.Shared;
using gAPI.Example.Shared.WssPublic;
using gAPI.Generated;
using gAPI.Core.Server.Fabric;

namespace gAPI.Test.AutoWss.Server;

public sealed class WssApi(IAuthenticationService auth, IClientContext clients, FabricClient fabric
#if WITH_BUS
    , IEndpointBus bus
#endif
    ) : IWssApi
{
    public Task<string> GetAuthenticatedUserId(CancellationToken ct) =>
        Task.FromResult(auth.UserId?.Value ?? throw new InvalidOperationException("No authenticated user."));

    public static string LastMessage { get; private set; } = string.Empty;
    public Task<string> GetTopology(CancellationToken ct) => Task.FromResult((fabric.Config.FabricConnectionString is null ? "Local" : "Fabric") +
#if WITH_BUS
        "/Bus"
#else
        "/NoBus"
#endif
    );
    public Task<int> GetBusProcessId(CancellationToken ct) =>
#if WITH_BUS
        bus.GetProcessId(ct);
#else
        Task.FromResult(-1);
#endif
    public Task<string> InvokeTask(string name, CancellationToken ct) =>
#if WITH_BUS
        bus.InvokeTask(name, ct);
#else
        Task.FromResult(name);
#endif

    public Task<Guid?> EchoNullableGuid(Guid? value, CancellationToken ct) => Task.FromResult(value);

    public Task SendNullableGuidToClient(Guid? value, CancellationToken ct) =>
        clients.WssHub.ToSession(auth.SessionId).ReceiveNullableGuid(value, ct);

    public async IAsyncEnumerable<string> InvokeList(string name, [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var item in new[] { "1", "2", "3" })
        {
            ct.ThrowIfCancellationRequested();
            yield return item;
        }
    }

    public void Ping(string value) => clients.WssHub.ToSession(auth.SessionId).Pong(value);

    public async Task StartServerTests(double time, CancellationToken ct)
    {
        var hub = clients.WssHub.ToSession(auth.SessionId);
        hub.SendAndForget("hub-notify", ct);
        await hub.Send("hub-send", ct);
        await hub.SendWithList(Items(), ct);
        if (!(await ReadList(hub.InvokeList("hub-list", ct), ct)).SequenceEqual(new[] { "1", "2", "3" })) throw new InvalidDataException("Hub stream changed.");
        if (!(await ReadList(hub.InvokeListWithList(Items(), ct), ct)).SequenceEqual(new[] { "1", "2", "3" })) throw new InvalidDataException("Hub bidirectional stream changed.");
    }
    public void SendAndForget(string message, CancellationToken ct)
    {
#if WITH_BUS
        bus.SendAndForget(message, ct);
#else
        LastMessage = message;
#endif
    }
    public Task Send(string message, CancellationToken ct)
    {
#if WITH_BUS
        return bus.Send(message, ct);
#else
        LastMessage = message; return Task.CompletedTask;
#endif
    }
    public async Task SendWithList(IAsyncEnumerable<string> list, CancellationToken ct)
    {
#if WITH_BUS
        await bus.SendWithList(list, ct);
#else
        LastMessage = string.Join(",", await ReadList(list, ct));
#endif
    }
    public Task<string> GetLastMessage(CancellationToken ct) =>
#if WITH_BUS
        bus.GetLastMessage(ct);
#else
        Task.FromResult(LastMessage);
#endif
    public async Task<string> InvokeTaskWithList(IAsyncEnumerable<string> list, CancellationToken ct)
    {
#if WITH_BUS
        return await bus.InvokeTaskWithList(list, ct);
#else
        return string.Join(",", await ReadList(list, ct));
#endif
    }
    public IAsyncEnumerable<string> InvokeListWithList(IAsyncEnumerable<string> list, CancellationToken ct) =>
#if WITH_BUS
        bus.InvokeListWithList(list, ct);
#else
        list;
#endif
    public void Pong(string value) => LastMessage = value;
    private static async IAsyncEnumerable<string> Items() { yield return "1"; await Task.Yield(); yield return "2"; yield return "3"; }
    private static async Task<List<string>> ReadList(IAsyncEnumerable<string> list, CancellationToken ct)
    {
        var result = new List<string>();
        await foreach (var item in list.WithCancellation(ct)) result.Add(item);
        return result;
    }
    public IAsyncEnumerable<byte[]> EchoBinaryItems(IAsyncEnumerable<byte[]> values, CancellationToken ct) => values;

    public Task<byte[]> EchoBytes(int tag, byte[] value, int length, CancellationToken ct) =>
        tag == 42 && value.Length == length ? Task.FromResult(value) : throw new InvalidDataException("Binary argument metadata changed.");

    public async Task<byte[]> EchoFormFile(string marker, IFormFile file, byte[] extra, CancellationToken ct)
    {
        if (marker != "upload" || !extra.SequenceEqual(new byte[] { 1, 2, 3 }) ||
            file.Name != "file" || file.FileName != "large.bin" || file.ContentType != "application/octet-stream" ||
            file.Headers["X-Form-Test"].ToString() != "metadata")
            throw new InvalidDataException("Form file metadata or adjacent arguments changed.");
        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        return buffer.ToArray();
    }

    public Task<long?> NullableFormFileLength(IFormFile? file, CancellationToken ct) => Task.FromResult(file?.Length);

    public async Task SendFormFile(IFormFile file, CancellationToken ct)
    {
        await using var stream = file.OpenReadStream();
        if (await CountStream(stream, ct) != file.Length)
            throw new InvalidDataException("Form file length changed.");
    }

    public async Task<long> CountStream(Stream source, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        long count = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) != 0)
            count += read;
        return count;
    }

    public async Task<Stream> DownloadStream(int length, CancellationToken ct) =>
        new MemoryStream(await DownloadBytes(length, ct), writable: false);

    public Task<byte[]> DownloadBytes(int length, CancellationToken ct) =>
        Task.FromResult(Enumerable.Range(0, length).Select(i => (byte)i).ToArray());

    public async IAsyncEnumerable<ReadOnlyMemory<byte>> VideoFeedTest([EnumeratorCancellation] CancellationToken ct)
    {
        yield return ReadOnlyMemory<byte>.Empty;
        yield return await DownloadBytes(1_100_000, ct);
        yield return new byte[] { 33, 99 };
    }
    public Task StartHubDisconnectProbe(string probeId, CancellationToken ct)
    {
        var hub = clients.WssHub.ToSession(auth.SessionId, TimeSpan.FromMinutes(10));
        _ = ObserveAsync(); return Task.CompletedTask;
        async Task ObserveAsync()
        {
            using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            try { await foreach (var _ in hub.InvokeList(probeId, guard.Token)) { } }
            catch (OperationCanceledException) when (!guard.IsCancellationRequested) { Console.WriteLine($"Hub stream probe {probeId} cancelled on disconnect"); }
        }
    }
}

public sealed class AnonymousOnlyApi : IAnonymousOnlyApi
{
    private static int NotificationCount;
    public void NotifyAnonymous() => Interlocked.Increment(ref NotificationCount);
    public Task SendAnonymous(CancellationToken ct) => Task.CompletedTask;
    public Task<string> ReadAnonymous(CancellationToken ct) => Task.FromResult("anonymous");
    public async IAsyncEnumerable<string> StreamAnonymous([EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        ct.ThrowIfCancellationRequested();
        yield return "anonymous";
    }

    public Task<int> GetAnonymousNotificationCount(CancellationToken ct) => Task.FromResult(Volatile.Read(ref NotificationCount));
}