using System.Net;
using System.Net.WebSockets;
using System.Threading.Channels;
using gAPI.Core.Client.Config;
using gAPI.Core.Client.Interfaces;
using gAPI.Core.Enums;
using gAPI.Core.Dtos;
using gAPI.Core.Ids;
using gAPI.Core.Serializers;
using gAPI.Generated;
using gAPI.Generated.WssEndpointSerializers;
using gAPI.Test.WssEndpoints.HomeContracts;
using gAPI.Test.WssEndpoints.LanContracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using HomeEndpoint = gAPI.Test.WssEndpoints.HomeContracts.Endpoint;
using LanEndpoint = gAPI.Test.WssEndpoints.LanContracts.Endpoint;

namespace gAPI.Test.WssEndpoints.Integration;

public class MultipleWssEndpointTests
{
    [Fact]
    public async Task GeneratedInterfacesUseTheirOwnConnectionAndAuthSession()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var ct = timeout.Token;
        await using var home = await ProbeServer.StartAsync(ct);
        await using var lan = await ProbeServer.StartAsync(ct);

        var services = new ServiceCollection()
            .AddAutoAuthClient<HomeEndpoint>(home.Config, useForAuthorization: true)
            .AddAutoAuthClient<LanEndpoint>(lan.Config)
            .AddAutoWssClient<HomeEndpoint>(home.Config)
            .AddAutoWssClient<LanEndpoint>(lan.Config);

        await using var provider = services.BuildServiceProvider();
        var homeWss = provider.GetRequiredKeyedService<IWssClientConnection>(typeof(HomeEndpoint));
        var lanWss = provider.GetRequiredKeyedService<IWssClientConnection>(typeof(LanEndpoint));
        var homeProxy = provider.GetRequiredService<IHomeProbe>();
        var lanProxy = provider.GetRequiredService<ILanProbe>();
        try
        {
            homeWss.Start(ct);
            lanWss.Start(ct);
            await Task.WhenAll(homeWss.WaitForConnectionAsync(ct), lanWss.WaitForConnectionAsync(ct));
            var firstHomeSocket = await home.Connections.Reader.ReadAsync(ct);
            var firstLanSocket = await lan.Connections.Reader.ReadAsync(ct);
            Assert.Equal(home.Session, firstHomeSocket.Request.Query["SessionId"].ToString());
            Assert.Equal(lan.Session, firstLanSocket.Request.Query["SessionId"].ToString());
            Assert.NotEqual(homeWss.SessionId, lanWss.SessionId);

            homeProxy.Probe("home first", ct);
            lanProxy.Probe("lan first", ct);
            var homeRequest = await home.Requests.Reader.ReadAsync(ct);
            var lanRequest = await lan.Requests.Reader.ReadAsync(ct);
            Assert.Equal(("home first", home.Session), homeRequest);
            Assert.Equal(("lan first", lan.Session), lanRequest);

            homeProxy.SendShared(new(new("home nested")), ct);
            lanProxy.SendShared(new(new("lan nested")), ct);
            Assert.Equal(("home nested", home.Session), await home.Requests.Reader.ReadAsync(ct));
            Assert.Equal(("lan nested", lan.Session), await lan.Requests.Reader.ReadAsync(ct));
            Assert.Single(typeof(MultipleWssEndpointTests).Assembly.GetTypes(),
                type => type.Name == "WssSharedPayloadSpanSerializer");
            Assert.Single(typeof(MultipleWssEndpointTests).Assembly.GetTypes(),
                type => type.Name == "WssSharedDetailSpanSerializer");

            // This probe server does not reply to application pings. A half-open socket must be replaced.
            Assert.False(await lanWss.CheckConnectionAsync(ct));
            var reconnect = lanWss.WaitForConnectionAsync(ct);
            homeProxy.Probe("home while lan reconnects", ct);
            Assert.Equal(("home while lan reconnects", home.Session), await home.Requests.Reader.ReadAsync(ct));

            var nextLanSocket = await lan.Connections.Reader.ReadAsync(ct);
            await reconnect;
            Assert.Equal(lan.Session, nextLanSocket.Request.Query["SessionId"].ToString());
            lanProxy.Probe("lan after reconnect", ct);
            Assert.Equal(("lan after reconnect", lan.Session), await lan.Requests.Reader.ReadAsync(ct));
            Assert.False(home.Connections.Reader.TryRead(out _));
        }
        finally
        {
            await timeout.CancelAsync();
        }
    }

    private sealed class ProbeServer : IAsyncDisposable
    {
        private readonly WebApplication App;
        public string Session { get; } = SessionId.New().Value;
        public Channel<HttpContext> Connections { get; } = Channel.CreateUnbounded<HttpContext>();
        public Channel<(string Value, string? Session)> Requests { get; } = Channel.CreateUnbounded<(string, string?)>();

        private ProbeServer(WebApplication app)
        {
            App = app;
            app.UseWebSockets();
            app.MapGet("/__state", (HttpContext context) =>
            {
                context.Response.Headers["X-SessionId"] = Session;
                return Results.Ok();
            });
            app.MapGet("/fabricr", ReceiveAsync);
        }

        public ClientConfig Config => new(App.Urls.Single(), new UriBuilder(App.Urls.Single()) { Scheme = "ws" }.Uri.AbsoluteUri.TrimEnd('/'));

        public static async Task<ProbeServer> StartAsync(CancellationToken ct)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
            var probe = new ProbeServer(builder.Build());
            try
            {
                await probe.App.StartAsync(ct);
                return probe;
            }
            catch
            {
                await probe.DisposeAsync();
                throw;
            }
        }

        private async Task ReceiveAsync(HttpContext context)
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            Connections.Writer.TryWrite(context);
            var buffer = new byte[8192];
            try
            {
                while (!context.RequestAborted.IsCancellationRequested)
                {
                    var length = 0;
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), context.RequestAborted);
                        if (result.MessageType == WebSocketMessageType.Close)
                            return;
                        length += result.Count;
                    }
                    while (!result.EndOfMessage && length < buffer.Length);
                    ReadRequest(buffer.AsSpan(0, length));
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
            {
            }
        }

        private void ReadRequest(ReadOnlySpan<byte> message)
        {
            var offset = 0;
            if (message.ReadWssClientToServerMessageEnum(ref offset) != WssClientToServerMessageEnum.SendAndForgetRequest)
                return;

            var request = message.ReadSendRequestClientDto(ref offset, 8192);
            using var payload = request.BinaryData;
            ReadOnlySpan<byte> arguments = payload.ReadOnlySpan;
            offset = 0;
            var value = request.Routing.MethodId.Value == nameof(IHomeProbe.SendShared)
                ? arguments.ReadWssSharedPayload(ref offset, 8192).Detail.Value
                : arguments.ReadString(ref offset, 8192);
            Requests.Writer.TryWrite((value, request.Routing.SessionId?.Value));
        }

        public ValueTask DisposeAsync() => App.DisposeAsync();
    }
}
