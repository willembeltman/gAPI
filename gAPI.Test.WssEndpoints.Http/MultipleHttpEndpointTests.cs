using System.Net;
using gAPI.Core.Client.Config;
using gAPI.Core.Client.Interfaces;
using gAPI.Core.Ids;
using gAPI.Core.Dtos;
using gAPI.Generated;
using gAPI.Test.WssEndpoints.HomeContracts;
using gAPI.Test.WssEndpoints.LanContracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using HomeEndpoint = gAPI.Test.WssEndpoints.HomeContracts.Endpoint;
using LanEndpoint = gAPI.Test.WssEndpoints.LanContracts.Endpoint;

namespace gAPI.Test.WssEndpoints.Http;

public class MultipleHttpEndpointTests
{
    [Fact]
    public async Task HttpClientAndSseConnectionUseTheSelectedEndpoint()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        await using var home = await StartAsync("HomeProbe", "home", ct);
        await using var lan = await StartAsync("LanProbe", "lan", ct);
        var services = new ServiceCollection()
            .AddAutoAuthClient<HomeEndpoint>(new ClientConfig(home.Urls.Single(), null), useForAuthorization: true)
            .AddAutoAuthClient<LanEndpoint>(new ClientConfig(lan.Urls.Single(), null))
            .AddAutoApiClient<HomeEndpoint>()
            .AddAutoApiClient<LanEndpoint>();

        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var homeAuth = provider.GetRequiredKeyedService<IClientAuthenticatedHttpClient>(typeof(HomeEndpoint));
        var lanAuth = provider.GetRequiredKeyedService<IClientAuthenticatedHttpClient>(typeof(LanEndpoint));
        await Task.WhenAll(homeAuth.GetStateDataAsync(true, ct), lanAuth.GetStateDataAsync(true, ct));
        Assert.NotEqual(homeAuth.SessionId, lanAuth.SessionId);
        Assert.Equal($"home:{homeAuth.SessionId}", await scope.ServiceProvider.GetRequiredService<IHomeProbe>().Identify(ct));
        Assert.Equal($"lan:{lanAuth.SessionId}", await scope.ServiceProvider.GetRequiredService<ILanProbe>().Identify(ct));
        Assert.Equal($"home:{homeAuth.SessionId}:home nested",
            await scope.ServiceProvider.GetRequiredService<IHomeProbe>().IdentifyShared(new(new("home nested")), ct));
        Assert.Equal($"lan:{lanAuth.SessionId}:lan nested",
            await scope.ServiceProvider.GetRequiredService<ILanProbe>().IdentifyShared(new(new("lan nested")), ct));
        Assert.Single(typeof(MultipleHttpEndpointTests).Assembly.GetTypes(),
                type => type.Name == "ApiSharedPayloadMultipartFormDataContentSerializer");
        Assert.Single(typeof(MultipleHttpEndpointTests).Assembly.GetTypes(),
                type => type.Name == "ApiSharedDetailMultipartFormDataContentSerializer");
        Assert.NotSame(provider.GetRequiredKeyedService<ISseClientConnection>(typeof(HomeEndpoint)),
            provider.GetRequiredKeyedService<ISseClientConnection>(typeof(LanEndpoint)));
    }

    private static async Task<WebApplication> StartAsync(string route, string name, CancellationToken ct)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        var session = SessionId.New();
        app.MapGet("/__state", (HttpContext context) =>
        {
            context.Response.Headers["X-SessionId"] = session.Value;
            return Results.Ok();
        });
        app.MapGet($"/{route}/Identify", (HttpContext context) =>
            Results.Json(new BaseResponseT<string>($"{name}:{context.Request.Headers["X-SessionId"]}")));
        app.MapPost($"/{route}/IdentifyShared", async (HttpContext context) =>
        {
            var form = await context.Request.ReadFormAsync(context.RequestAborted);
            var value = form["payload.Detail.Value"].ToString();
            return Results.Json(new BaseResponseT<string>($"{name}:{context.Request.Headers["X-SessionId"]}:{value}"));
        });
        try
        {
            await app.StartAsync(ct);
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }
}
