using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace gAPI.Test.Integration;

[Collection(ExampleFabricCollection.Name)]
public sealed class FabricStreamRecoveryTests(AutoBusFabricFixture fixture)
{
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
