extern alias AutoApiExample;

using System.Runtime.CompilerServices;
using gAPI.Core.Client.Config;
using gAPI.Core.Client.Interfaces;
using gAPI.Core.Interfaces;
using gAPI.Example.Shared.ApiPublic;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Http;
using System.Net;
using Xunit;
using ApiClientSetup = AutoApiExample::gAPI.Generated.AutoApiSseClientExtension;
using AuthClientSetup = AutoApiExample::gAPI.Generated.AddAutoAuthClientExtension;

namespace gAPI.Test.Integration;

[Collection(ExampleFabricCollection.Name)]
public sealed class AutoApiStreamingTests(AutoBusFabricFixture fixture)
{
    [Fact]
    public Task EchoesBinaryChunks_BeforeTheClientFinishesProducing()
        => RunWithClientAsync(async (api, ct) =>
        {
            var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var expected = new byte[] { 0, 255, 13, 10, 128 };
            await using var output = api.EchoUpload(Input(), ct).GetAsyncEnumerator(ct);
            Assert.True(await output.MoveNextAsync());
            Assert.Equal(expected, output.Current.ToArray());
            next.SetResult();
            Assert.True(await output.MoveNextAsync());
            Assert.Empty(output.Current.ToArray());
            Assert.True(await output.MoveNextAsync());
            Assert.Equal(128 * 1024, output.Current.Length);
            Assert.All(output.Current.ToArray(), b => Assert.Equal(0xE7, b));
            Assert.False(await output.MoveNextAsync());

            async IAsyncEnumerable<ReadOnlyMemory<byte>> Input([EnumeratorCancellation] CancellationToken inputCt = default)
            {
                yield return expected;
                await next.Task.WaitAsync(inputCt);
                yield return ReadOnlyMemory<byte>.Empty;
                yield return Enumerable.Repeat((byte)0xE7, 128 * 1024).ToArray();
            }
        });

    [Fact]
    public Task CombinesScalarArgumentsWithTypedStream_AndReturnsTaskResult()
        => RunWithClientAsync(async (api, ct) =>
        {
            Assert.Equal(15, await api.SumUpload(9, Values(), ct));
            static async IAsyncEnumerable<int> Values()
            {
                yield return 1;
                yield return 2;
                yield return 3;
            }
        });

    [Fact]
    public Task CancellingUpload_DisposesProducer_AndAllowsAFreshCall()
        => RunWithClientAsync(async (api, ct) =>
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var active = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cleanedUp = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = api.SumUpload(1, HeldValues(), cancel.Token);
            await active.Task.WaitAsync(ct);
            await cancel.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(8)));
            await cleanedUp.Task.WaitAsync(TimeSpan.FromSeconds(8), ct);
            Assert.Equal(2, await api.SumUpload(2, Empty(), ct));

            async IAsyncEnumerable<int> HeldValues([EnumeratorCancellation] CancellationToken inputCt = default)
            {
                try
                {
                    yield return 7;
                    active.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, inputCt);
                }
                finally { cleanedUp.TrySetResult(); }
            }

            static async IAsyncEnumerable<int> Empty()
            {
                yield break;
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task BinaryBodiesAndTypedItems_RoundTrip(bool minimal)
        => RunWithServicesAsync(async (services, ct) =>
        {
            var api = minimal
                ? new BinaryCalls(services.GetRequiredService<IBinaryMinimalApi>())
                : new BinaryCalls(services.GetRequiredService<IBinaryControllerApi>());
            var bytes = Enumerable.Range(0, 1_100_000).Select(i => (byte)i).ToArray();
            Assert.Equal(bytes, await api.EchoBytes(bytes, ct));
            Assert.Empty(await api.EchoBytes([], ct));
            Assert.Equal(bytes, (await api.EchoForm("form", bytes, ct)).ToArray());
            using var upload = new MemoryStream(bytes, writable: false);
            Assert.Equal(bytes.LongLength, await api.CountStream(upload, ct));
            Assert.True(upload.CanRead);
            upload.Position = 0;
            Assert.Equal(bytes.LongLength, await api.CountTaggedStream("stream", upload, ct));
            Assert.True(upload.CanRead);
            await Assert.ThrowsAsync<InvalidDataException>(() => api.EchoBytes(new byte[2 * 1024 * 1024 + 1], ct));

            await using (var download = await api.OpenDownload(false, ct))
            {
                using var output = new MemoryStream();
                await download.CopyToAsync(output, ct);
                Assert.Equal(new byte[] { 0, 17, 255 }, output.ToArray());
            }

            var items = new List<byte[]>();
            await foreach (var item in api.EchoItems(Items(), ct))
                items.Add(item);
            Assert.Equal(3, items.Count);
            Assert.Empty(items[0]);
            Assert.Equal(bytes, items[1]);
            Assert.Equal(new byte[] { 11, 12 }, items[2]);

            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(8));
                await using var partial = await api.OpenDownload(true, deadline.Token);
                var prefix = new byte[16];
                await partial.ReadExactlyAsync(prefix, deadline.Token);
                Assert.Equal(new byte[16], prefix);
            }
            Assert.Equal(new byte[] { 1, 2 }, await api.EchoBytes([1, 2], ct));
            if (!minimal)
                await VerifyWorkerStreamRelayAsync(services, ct);

            async IAsyncEnumerable<byte[]> Items()
            {
                yield return [];
                await Task.Yield();
                yield return bytes;
                yield return [11, 12];
            }
        });

    [Fact]
    public Task LargeMultipartFiles_PreserveFieldsAndLimits()
        => RunWithServicesAsync(async (services, ct) =>
        {
            const int itemLimit = gAPI.Core.Helpers.BinaryPayloadChunks.DefaultMaxItemBytes;
            const int largeFileSize = 32 * 1024 * 1024;
            (string Route, Func<string, IFormFile, IFormFile?, CancellationToken, Task<long>> Call)[] calls =
            [
                ("binarycontrollerapi", services.GetRequiredService<IBinaryControllerApi>().CountFormFiles),
                ("binaryminimalapi", services.GetRequiredService<IBinaryMinimalApi>().CountFormFiles)
            ];
            using var large = new MemoryStream(new byte[largeFileSize], writable: false);
            using var secondary = new MemoryStream(new byte[largeFileSize], writable: false);
            var oversized = new byte[itemLimit + 1];
            var authenticated = services.GetRequiredService<IClientAuthenticatedHttpClient>();
            using var http = new HttpClient { BaseAddress = authenticated.BaseUri };
            foreach (var (route, call) in calls)
            {
                // Both the native large file and optional metadata must reach the implementation.
                // A 32 MiB file exceeds Kestrel's default size limit (30,000,000 bytes).
                // FormFile creates and disposes its own bounded view of the underlying stream.
                Assert.Equal(largeFileSize, await call("multipart", File(large, largeFileSize), null, ct));
                Assert.Equal(2L * largeFileSize,
                    await call("multipart", File(large, largeFileSize), File(secondary, largeFileSize), ct));

                // Bypass the generated client's guard to exercise actual server-side rejection.
                using (var request = new HttpRequestMessage(HttpMethod.Post, $"/{route}/countformfiles"))
                {
                    request.Headers.Add("X-SessionId", authenticated.SessionId.Value);
                    var content = new MultipartFormDataContent();
                    request.Content = content;
                    content.Add(new StringContent("multipart"), "tag");
                    var fileContent = new ByteArrayContent(oversized);
                    fileContent.Headers.ContentType = new("application/octet-stream");
                    content.Add(fileContent, "value", "sample.bin");
                    using var response = await http.SendAsync(request, ct);
                    Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
                }

                // Rejected before opening/reading the file on the generated client.
                using var empty = new MemoryStream();
                await Assert.ThrowsAsync<InvalidDataException>(() =>
                    call("multipart", File(empty, itemLimit + 1), null, ct));
                Assert.Equal(largeFileSize, await call("multipart", File(large, largeFileSize), null, ct));
            }

            static IFormFile File(Stream input, long size) => new Microsoft.AspNetCore.Http.FormFile(input, 0, size, "client-name", "sample.bin")
            {
                Headers = new HeaderDictionary(),
                ContentType = "application/octet-stream"
            };
        }, gAPI.Core.Helpers.BinaryPayloadChunks.DefaultMaxItemBytes);

    private async Task VerifyWorkerStreamRelayAsync(IServiceProvider services, CancellationToken ct)
    {
        await fixture.GetWssServerAsync(ct);
        var api = services.GetRequiredService<IBinaryControllerApi>();
        var expected = new byte[] { 5, 0, 255, 17 };
        var actual = new byte[expected.Length];

        // The producer never completes normally but its first bytes must reach HTTP.
        await using (var stream = await api.OpenBusDownload(true, ct))
        {
            await stream.ReadExactlyAsync(actual, ct);
            Assert.Equal(expected, actual);
        }

        await using (var stream = await api.OpenBusDownload(false, ct))
        {
            await stream.ReadExactlyAsync(actual, ct);
            Assert.Equal(expected, actual);
            Assert.Equal(0, await stream.ReadAsync(actual, ct));
        }

        var bytes = Enumerable.Range(0, 1_100_000).Select(i => (byte)(i % 251)).ToArray();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var input = new gAPI.Core.Helpers.BinaryReadStream(Upload());
        await using var echoed = await api.EchoThroughBus("bus", input, ct);
        await echoed.ReadExactlyAsync(actual, ct);
        Assert.Equal(expected, actual);
        release.SetResult();
        using var output = new MemoryStream();
        await echoed.CopyToAsync(output, ct);
        Assert.Equal(bytes, output.ToArray());
        Assert.True(input.CanRead);

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Upload(
            [EnumeratorCancellation] CancellationToken uploadCt = default)
        {
            yield return expected;
            await release.Task.WaitAsync(uploadCt);
            yield return bytes;
        }
    }

    private sealed record BinaryCalls(
        Func<byte[], CancellationToken, Task<byte[]>> EchoBytes,
        Func<string, ReadOnlyMemory<byte>, CancellationToken, Task<ReadOnlyMemory<byte>>> EchoForm,
        Func<Stream, CancellationToken, Task<long>> CountStream,
        Func<string, Stream, CancellationToken, Task<long>> CountTaggedStream,
        Func<bool, CancellationToken, Task<Stream>> OpenDownload,
        Func<IAsyncEnumerable<byte[]>, CancellationToken, IAsyncEnumerable<byte[]>> EchoItems)
    {
        public BinaryCalls(IBinaryControllerApi api)
            : this(api.EchoBytes, api.EchoForm, api.CountStream, api.CountTaggedStream, api.OpenDownload, api.EchoItems) { }
        public BinaryCalls(IBinaryMinimalApi api)
            : this(api.EchoBytes, api.EchoForm, api.CountStream, api.CountTaggedStream, api.OpenDownload, api.EchoItems) { }
    }

    private Task RunWithClientAsync(Func<IApiApi, CancellationToken, Task> test) =>
        RunWithServicesAsync((services, ct) => test(services.GetRequiredService<IApiApi>(), ct));

    private async Task RunWithServicesAsync(Func<IServiceProvider, CancellationToken, Task> test, int maxItemBytes = 2 * 1024 * 1024)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        var endpoint = await fixture.GetApiServerAsync(ct);
        var config = new ClientConfig(endpoint.GetLeftPart(UriPartial.Authority), null) { MaxBinaryItemBytes = maxItemBytes };
        var services = new ServiceCollection().AddLogging();
        ApiClientSetup.AddAutoApiClient(services, config);
        AuthClientSetup.AddAutoAuthClient(services, config);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();
        var suffix = Guid.NewGuid().ToString("N");
        var account = scope.ServiceProvider.GetRequiredService<IAccountServiceApi>();
        const string password = "Local-example-only!42";
        var registered = await account.RegisterAsync("api-" + suffix, suffix + "@example.test", password, password, ct);
        Assert.True(registered.Success, registered.Error?.ToString());
        await test(scope.ServiceProvider, ct);
    }
}
