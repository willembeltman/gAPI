using gAPI.Core.Client.Config;
using gAPI.Core.Client.Interfaces;
using gAPI.Generated;
using gAPI.Test.WssEndpoints.HomeContracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace gAPI.Test.WssEndpoints.Legacy;

public class LegacyWssRegistrationTests
{
    [Fact]
    public void SingleEndpointKeepsExistingRegistration()
    {
        var config = new ClientConfig("http://localhost:5000", "ws://localhost:5000");
        var services = new ServiceCollection();
        services.AddAutoAuthClient(config);
        services.AddAutoWssClient(config);
        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IClientConnection>();
        Assert.Same(client, provider.GetRequiredService<IWssClientConnection>());
        Assert.Same(client.HomeProbe, provider.GetRequiredService<IHomeProbe>());
        Assert.Equal(config, client.Config);
    }
}
