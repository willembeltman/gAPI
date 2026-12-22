using gAPI.Core.Client.Razor;
using Microsoft.JSInterop;
using Xunit;

namespace gAPI.Test.Integration;

public class ListDataSourceInteropTests
{
    [Theory]
    [InlineData("intersectionObserver.register")]
    [InlineData("intersectionObserver.ensureVisible")]
    [InlineData("intersectionObserver.unregister")]
    public async Task BrowserDisconnectDoesNotEscapeObserverLifecycle(string disconnectedAt)
    {
        var js = new ObserverRuntime(disconnectedAt, new JSDisconnectedException("Disconnected for test."));
        await using (var source = CreateSource(js))
        {
            await source.AfterRenderAsync();
            Assert.Equal(disconnectedAt == "intersectionObserver.unregister", source.Registered);
        }

        Assert.Contains(disconnectedAt, js.Calls);
    }

    [Fact]
    public async Task UnexpectedJavaScriptErrorIsNotHidden()
    {
        var js = new ObserverRuntime("intersectionObserver.register", new JSException("Unexpected script failure."));
        await using var source = CreateSource(js);

        await Assert.ThrowsAsync<JSException>(source.AfterRenderAsync);
    }

    private static ListDataSource<object, int> CreateSource(IJSRuntime js) =>
        new(js, () => { }, _ => 0, (_, _, _, _) => throw new InvalidOperationException("Not a data-loading test."));

    private sealed class ObserverRuntime(string failAt, Exception failure) : IJSRuntime
    {
        public List<string> Calls { get; } = [];

        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
            Reply<T>(Calls, identifier, failAt, failure);

        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => Reply<T>(Calls, identifier, failAt, failure);

    }

    private static ValueTask<T> Reply<T>(List<string> calls, string identifier, string failAt, Exception failure)
    {
        calls.Add(identifier);
        return identifier == failAt ? ValueTask.FromException<T>(failure) : ValueTask.FromResult(default(T)!);
    }
}
