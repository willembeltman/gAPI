using gAPI.Core.Client.Interfaces;
using gAPI.Core.Client.Sse;
using gAPI.Core.Delegates;
using gAPI.Core.Ids;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace gAPI.Test.Integration;

public sealed class SseConnectionLifetimeTests
{
    [Fact]
    public async Task ReconnectCancelsOnlyTheOldAttempt_AndDisposeStopsReconnecting()
    {
        using var http = new SseHttpStub();
        using var subscription = new SseClientSubscription(
            NullLoggerFactory.Instance, http, null!, new ServiceId("test"), new ServiceSubscriptionId("sse"));
        var connection = subscription.ConnectAsync();

        try
        {
            await http.SecondAttempt.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(http.FirstAttemptToken.IsCancellationRequested);
            Assert.False(http.SecondAttemptToken.IsCancellationRequested);
            Assert.NotEqual(http.FirstAttemptToken, http.SecondAttemptToken);
        }
        finally
        {
            subscription.Dispose();
            await connection.WaitAsync(TimeSpan.FromSeconds(5));
        }

        Assert.True(http.SecondAttemptToken.IsCancellationRequested);
        Assert.Equal(2, http.Attempts);
        Assert.Null(subscription.ClientConnectionId);
        await subscription.ConnectAsync();
        Assert.Equal(2, http.Attempts);
    }

    private sealed class SseHttpStub : IClientAuthenticatedHttpClient
    {
        public int Attempts;
        public CancellationToken FirstAttemptToken;
        public CancellationToken SecondAttemptToken;
        public readonly TaskCompletionSource SecondAttempt = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<Stream> GetStreamAsync(string url, CancellationToken ct)
        {
            if (Interlocked.Increment(ref Attempts) == 1)
            {
                FirstAttemptToken = ct;
                return new MemoryStream(); // A closed SSE feed.
            }

            SecondAttemptToken = ct;
            SecondAttempt.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException("The read should end through cancellation.");
        }

        public event StateChangedHandler? OnStateHasChanged { add { } remove { } }
        public SessionId SessionId => throw new NotSupportedException();
        public UserId? UserId => null;
        public Uri? BaseUri => null;
        public Task<bool?> IsAuthenticatedAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public bool IsStateDataChanged() => throw new NotSupportedException();
        public Task<string> GetStateDataAsync(bool force = false, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateStateDataAsync(string? stateData, CancellationToken ct) => throw new NotSupportedException();
        public Task<HttpResponseMessage> GetAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task<HttpResponseMessage> PostAsync(string path, MultipartFormDataContent content, CancellationToken ct) => throw new NotSupportedException();
        public Task<HttpResponseMessage> PutAsync(string path, MultipartFormDataContent content, CancellationToken ct) => throw new NotSupportedException();
        public Task<HttpResponseMessage> DeleteAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        public void Dispose() { }
    }
}
