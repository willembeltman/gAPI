using gAPI.Core.Client.Interfaces;
using gAPI.Core.Dtos;
using gAPI.Core.Helpers;
using gAPI.Core.Ids;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Components.WebAssembly.Http;

namespace gAPI.Core.Client.Sse;

/// <summary>Registers arguments for the existing SSE pull / response path.</summary>
public sealed class ApiInputStreams : IAsyncDisposable
{
    private static readonly ServiceId InputService = new("gapi-api-stream");
    private readonly SseClientSubscription subscription;
    private readonly CancellationTokenSourceDispose timeout;
    private readonly RoutingDto routing;
    private readonly Task connection;
    private readonly List<int> arguments = [];
    private readonly int maxBinaryItemBytes;
    private bool segmentedBinary;

    private ApiInputStreams(ILoggerFactory logger, IClientAuthenticatedHttpClient http,
        ISseClientConnection clientConnection, string method, CancellationToken ct)
    {
        maxBinaryItemBytes = http.MaxBinaryItemBytes;
        var id = new ServiceSubscriptionId(Guid.NewGuid().ToString("N"));
        subscription = new(logger, http, clientConnection, InputService, id);
        timeout = new(TimeSpan.FromMinutes(2), ct);
        routing = new(new("Local"), new(-1), RequestId.New(), InputService, new(method),
            false, false, timeout.TimeoutDuration, null, null);
        connection = subscription.ConnectAsync();
    }

    public static async Task<ApiInputStreams> OpenAsync(ILoggerFactory logger, IClientAuthenticatedHttpClient http,
        ISseClientConnection clientConnection, string method, CancellationToken ct)
    {
        var streams = new ApiInputStreams(logger, http, clientConnection, method, ct);
        try
        {
            while (!streams.subscription.Initialized)
            {
                if (streams.connection.IsCompleted)
                    throw new IOException("AutoAPI could not open the SSE stream for input arguments.");
                await Task.Delay(20, streams.timeout.Token);
            }
            return streams;
        }
        catch
        {
            await streams.DisposeAsync();
            throw;
        }
    }

    public static void EnableResponseStreaming(HttpRequestMessage request)
    {
        if (OperatingSystem.IsBrowser())
            request.SetBrowserResponseStreamingEnabled(true);
    }

    public void Add<T>(int index, IAsyncEnumerable<T> source)
    {
        subscription.RegisterAsyncEnumerableArgument(routing, index, source, value =>
        {
            timeout.Reset();
            return ApiEnumerablePayload.Serialize(value);
        },
            timeout, () => Task.CompletedTask);
        arguments.Add(index);
    }

    public void AddBinary<T>(int index, IAsyncEnumerable<T> source, Func<T, ReadOnlyMemory<byte>> asBytes)
    {
        segmentedBinary = true;
        Add(index, BinaryPayloadChunks.EncodeItems(source, asBytes,
            BinaryPayloadChunks.DefaultSsePackageBudget, maxBinaryItemBytes, timeout.Token));
    }

    public void WriteControls(MultipartFormDataContent control)
    {
        control.Add(new StringContent(subscription.ServiceSubscriptionId.Value), "__gapiStreamSubscription");
        control.Add(new StringContent(routing.RequestId.Value), "__gapiStreamRequest");
        if (segmentedBinary)
            control.Add(new StringContent("true"), "__gapiStreamBinary");
    }

    public async ValueTask DisposeAsync()
    {
        await timeout.CancelAsync();
        subscription.Dispose();
        try
        {
            foreach (var index in arguments)
                await subscription.UnRegisterAsyncEnumerableArgument(routing, index);
            await connection;
        }
        finally { timeout.Dispose(); }
    }
}
