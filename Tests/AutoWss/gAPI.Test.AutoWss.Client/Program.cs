using gAPI.Core.Client.Interfaces;
using gAPI.Core.Client.Wss;
using gAPI.Core.Interfaces;
using gAPI.Generated;
using gAPI.Test.AutoWss.Client;
using gAPI.Test.AutoWss.Shared;
using gAPI.Example.Shared.WssPublic;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Net;
using System.Text.Json;
using System.Runtime.CompilerServices;
using Xunit;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddAutoWssClient(builder.Configuration);
builder.Services.AddAutoAuthClient(builder.Configuration);
var navigation = new TestNavigation();
builder.Services.AddSingleton<IUriNavigationManager>(navigation);
using var host = builder.Build();
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var ct = timeout.Token;
var suffix = Guid.NewGuid().ToString("N");
const string password = "Local-endpoint-test!42";
var anonymousBuilder = Host.CreateApplicationBuilder(args);
anonymousBuilder.Services.AddAutoWssClient(anonymousBuilder.Configuration);
anonymousBuilder.Services.AddAutoAuthClient(anonymousBuilder.Configuration);
anonymousBuilder.Services.AddSingleton<IUriNavigationManager>(new TestNavigation());
using (var anonymousHost = anonymousBuilder.Build())
{
    await anonymousHost.StartAsync(ct);
    try
    {
        await anonymousHost.Services.GetRequiredService<IWssClientConnection>().WaitForConnectionAsync(ct);
        var anonymousApi = anonymousHost.Services.GetRequiredService<IAnonymousOnlyApi>();
        var count = await anonymousApi.GetAnonymousNotificationCount(ct);
        anonymousApi.NotifyAnonymous();
        while (await anonymousApi.GetAnonymousNotificationCount(ct) == count)
            await Task.Delay(20, ct);
        await anonymousApi.SendAnonymous(ct);
        Assert.Equal("anonymous", await anonymousApi.ReadAnonymous(ct));
        Assert.Equal(new[] { "anonymous" }, await ReadList(anonymousApi.StreamAnonymous(ct), ct));
    }
    finally { await anonymousHost.StopAsync(ct); }
}
var registered = await host.Services.GetRequiredService<IAccountServiceApi>().RegisterAsync("wss-" + suffix, suffix + "@example.test", password, password, ct);
Assert.True(registered.Success, $"Local test account registration failed: {registered.Error}");
await host.StartAsync(ct);
try
{
    var connection = Assert.IsAssignableFrom<WssClientConnection>(host.Services.GetRequiredService<IWssClientConnection>());
    await connection.WaitForConnectionAsync(ct);
    while (connection.ClientConnectionId.Value < 0) await Task.Delay(20, ct);
    var anonymousOnly = host.Services.GetRequiredService<IAnonymousOnlyApi>();
    await Assert.ThrowsAsync<gAPI.Core.Helpers.RemoteException>(() => anonymousOnly.SendAnonymous(ct));
    await Assert.ThrowsAsync<gAPI.Core.Helpers.RemoteException>(() => anonymousOnly.ReadAnonymous(ct));
    await Assert.ThrowsAsync<gAPI.Core.Helpers.RemoteException>(() => ReadList(anonymousOnly.StreamAnonymous(ct), ct));
    var notificationCount = await anonymousOnly.GetAnonymousNotificationCount(ct);
    anonymousOnly.NotifyAnonymous();
    await Task.Delay(100, ct);
    Assert.Equal(notificationCount, await anonymousOnly.GetAnonymousNotificationCount(ct));
    Console.WriteLine("Anonymous-only WSS dispatch passed (void, Task, Task<T>, stream).");
    var expected = builder.Configuration["ExpectedTopology"]!;
    var api = host.Services.GetRequiredService<IWssApi>();
    var hub = host.Services.GetRequiredService<WssHub>();
    using var http = new HttpClient { BaseAddress = new Uri(builder.Configuration["ApiBackendUrl"]!) };
    http.DefaultRequestHeaders.Add("X-SessionId", connection.SessionId.Value);
    await hub.Subscribed.Task.WaitAsync(ct);
    using var topology = JsonDocument.Parse(await http.GetStringAsync("/test/topology", ct));
    Assert.Equal(expected, topology.RootElement.GetProperty("topology").GetString());
    if (expected.StartsWith("Local")) { Assert.Equal("Local", connection.FabricManagerId.Value); Assert.Equal(-1, connection.FabricConnectionId.Value); }
    else { Assert.NotEqual("Local", connection.FabricManagerId.Value); Assert.True(connection.FabricConnectionId.Value >= 0); }
    var busProcess = topology.RootElement.GetProperty("busProcess").GetInt32();
    if (expected.EndsWith("/Bus")) { Assert.True(busProcess > 0); Assert.NotEqual(Environment.ProcessId, busProcess); Assert.NotEqual(topology.RootElement.GetProperty("serverProcess").GetInt32(), busProcess); } else Assert.Equal(-1, busProcess);
    Assert.False(string.IsNullOrWhiteSpace(await api.GetAuthenticatedUserId(ct)));
    Assert.Equal(suffix, await api.InvokeTask(suffix, ct));

    navigation.Path = "second-page?secret=ignored";

    // Concurrent liveness probes must all receive a pong without disconnecting.
    var checks = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => connection.CheckConnectionAsync(ct)));
    Assert.All(checks, result => Assert.True(result));
    Assert.Null(await api.EchoNullableGuid(null, ct));
    Assert.Equal(Guid.Empty, await api.EchoNullableGuid(Guid.Empty, ct));

    var received = new List<string>();
    await foreach (var item in api.InvokeList("local stream", ct))
        received.Add(item);
    Assert.Equal(new[] { "1", "2", "3" }, received);

    var expectedBytes = Enumerable.Range(0, 1_100_000).Select(i => (byte)i).ToArray();
    Assert.Equal(expectedBytes, await api.DownloadBytes(expectedBytes.Length, ct));
    Assert.Equal(new byte[] { 1, 2 }, await api.EchoBytes(42, new byte[] { 1, 2 }, 2, ct));
    Assert.Equal(expectedBytes, await api.EchoBytes(42, expectedBytes, expectedBytes.Length, ct));
    // A large IFormFile must be streamed in bounded packets, not packed inline.
    var fileBytes = new byte[7 * 1024 * 1024];
    new Random(42).NextBytes(fileBytes);
    using var fileStream = new MemoryStream(fileBytes);
    var file = new FormFile(fileStream, 0, fileBytes.Length, "file", "large.bin")
    {
        Headers = new HeaderDictionary(),
        ContentType = "application/octet-stream",
        ContentDisposition = "form-data; name=file; filename=large.bin"
    };
    file.Headers["X-Form-Test"] = "metadata";
    Assert.Equal(fileBytes, await api.EchoFormFile("upload", file, [1, 2, 3], ct));
    Assert.Equal(fileBytes.LongLength, await api.NullableFormFileLength(file, ct));
    Assert.Null(await api.NullableFormFileLength(null, ct));
    using var emptyStream = new MemoryStream();
    var emptyFile = new FormFile(emptyStream, 0, 0, "file", "empty.bin")
    {
        Headers = new HeaderDictionary(),
        ContentType = "application/octet-stream"
    };
    Assert.Equal(0L, await api.NullableFormFileLength(emptyFile, ct));
    await api.SendFormFile(file, ct);
    await using (var upload = new MemoryStream(expectedBytes, writable: false))
        Assert.Equal(expectedBytes.LongLength, await api.CountStream(upload, ct));
    await using (var stream = await api.DownloadStream(expectedBytes.Length, ct))
    {
        Assert.False(stream.CanSeek);
        using var output = new MemoryStream();
        await stream.CopyToAsync(output, ct);
        Assert.Equal(expectedBytes, output.ToArray());
    }
    await using (var stream = await api.DownloadStream(expectedBytes.Length, ct))
    {
        var prefix = new byte[53];
        Assert.Equal(prefix.Length, await stream.ReadAsync(prefix, ct));
        Assert.Equal(expectedBytes[..prefix.Length], prefix);
    }
    Assert.Equal(suffix, await api.InvokeTask(suffix, ct));

    var binaryItems = new List<byte[]>();
    await foreach (var item in api.VideoFeedTest(ct))
        binaryItems.Add(item.ToArray());
    Assert.Equal(3, binaryItems.Count);
    Assert.Empty(binaryItems[0]);
    Assert.Equal(expectedBytes, binaryItems[1]);
    Assert.Equal(new byte[] { 33, 99 }, binaryItems[2]);

    var echoed = new List<byte[]>();
    await foreach (var item in api.EchoBinaryItems(Upload(expectedBytes), ct))
        echoed.Add(item);
    Assert.Equal(3, echoed.Count);
    Assert.Empty(echoed[0]);
    Assert.Equal(expectedBytes, echoed[1]);
    Assert.Equal(new byte[] { 7 }, echoed[2]);


    Console.WriteLine("WSS binary and typed endpoint calls passed");
    // The original standalone analytics check, now through the separate test server.
    var analyticsDeadline = DateTime.UtcNow.AddSeconds(12);
    while (true)
    {
        using var json = JsonDocument.Parse(await http.GetStringAsync("/test/diagnostics", ct));
        var traffic = json.RootElement.GetProperty("traffic");
        var requests = json.RootElement.GetProperty("requests").EnumerateArray().ToArray();
        var invokeCount = Count("/InvokeTask"); var formCount = Count("/EchoFormFile"); var binaryCount = Count("/EchoBytes");
        if (invokeCount >= 2 && formCount >= 1 && binaryCount >= 2)
        {
            Assert.Equal(2, invokeCount); Assert.Equal(1, formCount); Assert.Equal(2, binaryCount);
            Assert.Equal(new[] { "/first-page", "/second-page" }, requests.Where(x => x.GetProperty("method").GetString()!.EndsWith("/InvokeTask")).Select(x => WebUtility.UrlDecode(x.GetProperty("route").GetString()!)).Order().ToArray());
            Assert.True(traffic.GetProperty("wssCallsTotal").GetInt64() >= 2);
            break;
        }
        Assert.True(DateTime.UtcNow < analyticsDeadline, "Analytics did not record expected calls.");
        await Task.Delay(100, ct);
        int Count(string name) => requests.Where(x => x.GetProperty("method").GetString()!.StartsWith("WSS ") && x.GetProperty("method").GetString()!.EndsWith(name)).Sum(x => x.GetProperty("count").GetInt32());
    }
    Console.WriteLine("WSS analytics passed");
    api.SendAndForget("notify", ct);
    while (await http.GetStringAsync("/test/receipt", ct) != "notify") await Task.Delay(20, ct);
    await api.Send("send", ct); Assert.Equal("send", await http.GetStringAsync("/test/receipt", ct));
    await api.SendWithList(Items(), ct); Assert.Equal("1,2,3", await http.GetStringAsync("/test/receipt", ct));
    Assert.Equal("1,2,3", await api.InvokeTaskWithList(Items(), ct));
    Assert.Equal(new[] { "1", "2", "3" }, await ReadList(api.InvokeListWithList(Items(), ct), ct));
    foreach(var guid in new Guid?[] { null, Guid.Empty, new Guid("00112233-4455-6677-8899-aabbccddeeff") })
    {
        Assert.Equal(guid, await api.EchoNullableGuid(guid, ct));
        await api.SendNullableGuidToClient(guid, ct);
        Assert.Equal(guid, await hub.ReceivedGuids.Reader.ReadAsync(ct));
    }
    api.Ping(suffix); Assert.Equal(suffix, await hub.PongReceived.Task.WaitAsync(ct));
    using var hubTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
    hubTimeout.CancelAfter(TimeSpan.FromSeconds(15));
    await api.StartServerTests(0, hubTimeout.Token);
    Assert.Equal("hub-notify", await hub.Notifications.Reader.ReadAsync(ct));
    Assert.Equal("hub-send", await hub.Sends.Reader.ReadAsync(ct));
    Assert.Equal("1,2,3", await hub.ListSends.Reader.ReadAsync(ct));
    Console.WriteLine("Generated hosted hub callbacks passed");
    var active = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
    var id = connection.ClientConnectionId;
    var request = api.InvokeTaskWithList(HeldInput(active), cancel.Token);
    await active.Task.WaitAsync(ct); Assert.False(request.IsCompleted); await cancel.CancelAsync();
    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(8)));
    Assert.Equal("after cancellation", await api.InvokeTask("after cancellation", ct)); Assert.Equal(id, connection.ClientConnectionId);
    Console.WriteLine($"PASS {expected}");
}
finally { using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5)); await host.StopAsync(stop.Token); }

static async IAsyncEnumerable<byte[]> Upload(byte[] value) { yield return []; await Task.Yield(); yield return value; yield return [7]; }
static async IAsyncEnumerable<string> Items() { yield return "1"; await Task.Yield(); yield return "2"; yield return "3"; }
static async IAsyncEnumerable<string> HeldInput(TaskCompletionSource active, [EnumeratorCancellation] CancellationToken ct = default) { yield return "first"; active.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
static async Task<List<string>> ReadList(IAsyncEnumerable<string> list, CancellationToken ct) { var values = new List<string>(); await foreach(var item in list.WithCancellation(ct)) values.Add(item); return values; }
sealed class TestNavigation : IUriNavigationManager { public string Path { get; set; } = "first-page"; public string GetPathAndQuery() => Path; }
