using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace gAPI.Test.Integration;

[Collection(ExampleFabricCollection.Name)]
public sealed class FabricStreamRecoveryTests(AutoBusFabricFixture fixture)
{
    [Fact]
    public async Task RequestTimeout_DoesNotDisconnectFabric()
    {
        using var overall = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = overall.Token;
        await fixture.GetWssServerAsync(ct);
        var bus = fixture.BusContext.WssBus;
        var connected = await WaitForExampleAsync();
        Assert.Equal("Hoi terug", connected);
        var connectionId = fixture.BusFabricConnectionId;

        var inputRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timedCall = bus.ToAny(TimeSpan.FromSeconds(3)).InvokeTaskWithList(HeldInput(inputRequested), ct);
        await inputRequested.Task.WaitAsync(ct);
        Assert.False(timedCall.IsCompleted, "The call must still be waiting for input.");

        var outcome = await Record.ExceptionAsync(() => timedCall.WaitAsync(TimeSpan.FromSeconds(8), ct));
        Assert.True(timedCall.IsCompleted, $"The request did not time out itself: {outcome}");
        Assert.True(outcome is OperationCanceledException or TimeoutException, $"Unexpected error: {outcome}");
        Assert.Equal("Hoi terug", await bus.ToAny(TimeSpan.FromSeconds(3)).InvokeTask("after timeout", ct));
        Assert.Equal(connectionId, fixture.BusFabricConnectionId);

        async Task<string> WaitForExampleAsync()
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                try { return await bus.ToAny(TimeSpan.FromSeconds(3)).InvokeTask("ready", ct); }
                catch (gAPI.Core.Helpers.RemoteException) when (!ct.IsCancellationRequested)
                {
                    await Task.Delay(150, ct);
                }
            }
        }
    }

    private static async IAsyncEnumerable<string> HeldInput(
        TaskCompletionSource inputRequested,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        yield return "first";
        inputRequested.TrySetResult();
        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
    }

    [Fact]
    public async Task ActiveServerStream_EndsAndCanBeReopened_AfterTwoFabricRestarts()
    {
        using var overall = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var bus = fixture.BusContext.WssBus;

        for (var cycle = 0; cycle < 2; cycle++)
        {
            await using var oldStream = await OpenStreamAsync(overall.Token);
            await fixture.RestartFabricAsync(overall.Token);

            // The old call must end by itself, not because this test cancels it.
            var outcome = await Record.ExceptionAsync(async () =>
            {
                async Task DrainAsync()
                {
                    while (await oldStream.MoveNextAsync())
                    {
                    }
                }

                await DrainAsync().WaitAsync(TimeSpan.FromSeconds(12), overall.Token);
            });
            Assert.False(overall.IsCancellationRequested, "The overall test deadline elapsed.");
            Assert.True(outcome is null or OperationCanceledException or IOException,
                $"Old stream did not close normally after Fabric restart {cycle + 1}: {outcome}");

            await using var recovered = await OpenStreamAsync(overall.Token);
            Assert.True(await recovered.MoveNextAsync(),
                $"Fabric restart {cycle + 1}: recovered stream ended after its first chunk.");
            Assert.Equal(256, recovered.Current.Length);
        }

        async Task<IAsyncEnumerator<ReadOnlyMemory<byte>>> OpenStreamAsync(CancellationToken ct)
        {
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (true)
            {
                var stream = bus.ToAny(TimeSpan.FromSeconds(5)).VideoFeedTest(ct).GetAsyncEnumerator(ct);
                try
                {
                    if (await stream.MoveNextAsync())
                    {
                        Assert.Equal(256, stream.Current.Length);
                        return stream;
                    }
                }
                catch (Exception ex) when (DateTime.UtcNow < deadline && !ct.IsCancellationRequested &&
                    ex is OperationCanceledException or IOException or gAPI.Core.Helpers.RemoteException)
                {
                    // Fabric is running before its clients finish registering their handlers.
                }
                catch
                {
                    await stream.DisposeAsync();
                    throw;
                }

                await stream.DisposeAsync();
                Assert.True(DateTime.UtcNow < deadline, "The example server never resumed sending chunks.");
                await Task.Delay(150, ct);
            }
        }
    }
}
