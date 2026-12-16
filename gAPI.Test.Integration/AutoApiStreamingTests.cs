extern alias AutoApiExample;

using System.Runtime.CompilerServices;
using gAPI.Core.Client.Config;
using gAPI.Core.Interfaces;
using gAPI.Example.Shared.ApiPublic;
using Microsoft.Extensions.DependencyInjection;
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

    private async Task RunWithClientAsync(Func<IApiApi, CancellationToken, Task> test)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var ct = timeout.Token;
        var endpoint = await fixture.GetApiServerAsync(ct);
        var config = new ClientConfig(endpoint.GetLeftPart(UriPartial.Authority), null);
        var services = new ServiceCollection().AddLogging();
        ApiClientSetup.AddAutoApiClient(services, config);
        AuthClientSetup.AddAutoAuthClient(services, config);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var suffix = Guid.NewGuid().ToString("N");
        var account = scope.ServiceProvider.GetRequiredService<IAccountServiceApi>();
        const string password = "Local-example-only!42";
        var registered = await account.RegisterAsync("api-" + suffix, suffix + "@example.test", password, password, ct);
        Assert.True(registered.Success, registered.Error?.ToString());
        await test(scope.ServiceProvider.GetRequiredService<IApiApi>(), ct);
    }
}
