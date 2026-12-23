using gAPI.Core.Ids;
using gAPI.Generated;
using gAPI.Test.AutoBus.Shared;
using Microsoft.AspNetCore.Http;
namespace gAPI.Test.AutoBus.Client;
public static class BusTests
{
    public static async Task RunAsync(IBusContext context, CancellationToken ct)
    {
        var bus = context.WssBus.ToAny(TimeSpan.FromSeconds(30));
        var metadata = context.TestBusMetadata.ToAny(TimeSpan.FromSeconds(30));
        await Check("Task<T>", async () => Equal("ready", await bus.InvokeTask("ready", ct)));
        await Check("void", async () => { bus.SendAndForget("fire", ct); for (var i = 0; i < 10; i++) { if (await metadata.GetReceived(ct) == "fire") return; await Task.Delay(100, ct); } throw new Exception("Fire and forget not received"); });
        await Check("Task", async () => { await bus.Send("send", ct); Equal("send", await metadata.GetReceived(ct)); });
        await Check("Task with stream argument", async () => { await bus.SendWithList(Items(), ct); Equal("1,2,3", await metadata.GetReceived(ct)); });
        await Check("Task<T> with stream argument", async () => Equal("1,2,3", await bus.InvokeTaskWithList(Items(), ct)));
        await Check("IAsyncEnumerable<T>", async () => Equal("1,2,3", string.Join(",", await Collect(bus.InvokeList("1", ct), ct))));
        await Check("bidirectional IAsyncEnumerable<T>", async () => Equal("1,2,3", string.Join(",", await Collect(bus.InvokeListWithList(Items(), ct), ct))));
        await Check("targeted connection", async () => { var id = await metadata.GetConnection(ct); Equal("target", await context.WssBus.ToBusConnection(id, TimeSpan.FromSeconds(30)).InvokeTask("target", ct)); });
        await Check("targeted subscription", async () => { var id = await metadata.GetSubscription(ct); Equal("target", await context.WssBus.ToServiceSubscription(id, TimeSpan.FromSeconds(30)).InvokeTask("target", ct)); });
        await Check("fanout", async () => { context.WssBus.ToAll().Pong("fanout"); for (var i = 0; i < 10; i++) { if (await metadata.GetReceived(ct) == "fanout") return; await Task.Delay(100, ct); } throw new Exception("Fanout not received"); });
        await Check("server to client via hosted service", async () => { await bus.StartServiceTests(SessionId.New(), ct); await bus.DoPing(); });
        var bytes = Enumerable.Range(0, 1_100_000).Select(i => (byte)(i % 251)).ToArray();
        await Check("binary item", async () => { Bytes(bytes, await bus.EchoBinaryItem("bus", bytes, ct)); Bytes([], await bus.EchoBinaryItem("bus", [], ct)); });
        await Check("binary stream", async () => { await using var stream = await bus.OpenBinaryStream(false, ct); using var output = new MemoryStream(); await stream.CopyToAsync(output, ct); Bytes([5,0,255,17], output.ToArray()); using var input = new MemoryStream(bytes); await using var echo = await bus.EchoBinaryStream(input, ct); using var echoed = new MemoryStream(); await echo.CopyToAsync(echoed, ct); Bytes(bytes, echoed.ToArray()); });
        await Check("binary enumerable boundaries", async () => { var items = await Collect(bus.EchoBinaryItems(BinaryItems(bytes), ct), ct); Equal(3, items.Count); Bytes([], items[0].ToArray()); Bytes(bytes, items[1].ToArray()); Bytes([43], items[2].ToArray()); });
        await Check("form file and metadata", async () => { using var upload = new MemoryStream(bytes); var file = CreateFile(upload); Bytes(bytes, await bus.EchoFormFile("bus", file, ct)); Equal(bytes.LongLength, await bus.FormFileLength(file, ct)); await bus.CheckFormFile(file, ct); var lengths = await Collect(bus.FormFileLengths(file, ct), ct); Equal(bytes.LongLength, lengths.Single()); Equal(-1L, await bus.FormFileLength(null, ct)); Equal(-1L, (await Collect(bus.FormFileLengths(null, ct), ct)).Single()); });
        await Check("cancel video stream", async () => { using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct); await using var reader = bus.VideoFeedTest(cancel.Token).GetAsyncEnumerator(cancel.Token); if (!await reader.MoveNextAsync()) throw new Exception("No frame"); Equal(256, reader.Current.Length); await cancel.CancelAsync(); });
        await Check("connection usable after cancellation", async () => Equal("after", await bus.InvokeTask("after", ct)));
        await RunPersistentAsync(context, "normal", ct);
        Console.WriteLine("ALL AUTOBUS TESTS PASSED");
    }
    public static async Task RunPersistentAsync(IBusContext context, string mode, CancellationToken ct)
    {
        var bus = context.TestPersistentBus.ToAny(TimeSpan.FromSeconds(20));
        var metadata = context.TestPersistentMetadata.ToAny(TimeSpan.FromSeconds(20));
        if (mode == "enqueue")
        {
            await bus.Deliver("retry", ct);
            Console.WriteLine("PERSISTENT ACCEPTED OFFLINE");
            return;
        }

        if (mode == "verify")
        {
            await WaitForDeliveryAsync(metadata, "retry", ct);
            if (await metadata.GetAttempts(ct) < 2) throw new Exception("Failed message was not retried.");
            Console.WriteLine("PERSISTENT REDELIVERY PASSED");
            return;
        }

        await Check("persistent admission before execution", async () =>
        {
            var value = "persistent-" + Guid.NewGuid().ToString("N");
            await bus.Deliver(value, ct);
            if (await metadata.GetDelivered(ct) == value) throw new Exception("Persistent call waited for the handler.");
            await WaitForDeliveryAsync(metadata, value, ct);
        });
        await Check("explicit transient override", async () =>
        {
            var value = "transient-" + Guid.NewGuid().ToString("N");
            await context.TestPersistentBus.ToAny(deliveryMode: gAPI.Core.Enums.DeliveryMode.Transient).Deliver(value, ct);
            Equal(value, await metadata.GetDelivered(ct));
        });
        await Check("persistent route and method validation", async () =>
        {
            await Reject(() => context.TestPersistentBus.ToAll().Deliver("invalid", ct));
            await Reject(() => context.TestPersistentMetadata.ToAny(deliveryMode: gAPI.Core.Enums.DeliveryMode.Persistent).GetDelivered(ct));
            await Reject(() => context.WssBus.ToAny(deliveryMode: gAPI.Core.Enums.DeliveryMode.Persistent).SendWithList(Items(), ct));
            await Reject(() => { context.WssBus.ToAny(deliveryMode: gAPI.Core.Enums.DeliveryMode.Persistent).Pong("invalid"); return Task.CompletedTask; });
        });
    }

    private static async Task WaitForDeliveryAsync(ITestPersistentMetadata bus, string value, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(35));
        while (await bus.GetDelivered(limit.Token) != value)
            await Task.Delay(200, limit.Token);
    }

    private static async Task Reject(Func<Task> action)
    {
        try { await action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Invalid persistent call was not rejected.");
    }

    private static async Task Check(string name, Func<Task> test) { await test(); Console.WriteLine("PASS: " + name); }
    private static void Equal<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}, received {actual}"); }
    private static void Bytes(byte[] expected, byte[] actual) { if (!expected.AsSpan().SequenceEqual(actual)) throw new Exception("Binary content mismatch"); }
    private static async Task<List<T>> Collect<T>(IAsyncEnumerable<T> items, CancellationToken ct) { var result = new List<T>(); await foreach (var item in items.WithCancellation(ct)) result.Add(item); return result; }
    private static async IAsyncEnumerable<string> Items() { yield return "1"; await Task.Yield(); yield return "2"; yield return "3"; }
    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> BinaryItems(byte[] bytes) { yield return ReadOnlyMemory<byte>.Empty; await Task.Yield(); yield return bytes; yield return new byte[] { 43 }; }
    private static IFormFile CreateFile(MemoryStream stream) => new FormFile(stream, 0, stream.Length, "file", "upload.bin") { Headers = new HeaderDictionary { ["X-Test"] = "bus" }, ContentType = "application/octet-stream", ContentDisposition = "form-data; name=file; filename=upload.bin" };
}
