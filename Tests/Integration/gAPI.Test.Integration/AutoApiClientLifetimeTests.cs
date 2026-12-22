extern alias AutoApiExample;
using gAPI.Core.Client.Config;
using gAPI.Core.Client.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using ApiClientSetup = AutoApiExample::gAPI.Generated.AutoApiSseClientExtension;
using AuthClientSetup = AutoApiExample::gAPI.Generated.AddAutoAuthClientExtension;
using GeneratedConnection = AutoApiExample::gAPI.Generated.IClientConnection;

namespace gAPI.Test.Integration;

public sealed class AutoApiClientLifetimeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HostedConnectionAndAuthenticationValidateInBothRegistrationOrders(bool authFirst)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var config = new ClientConfig("http://localhost:19511", null);
        if (authFirst) AuthClientSetup.AddAutoAuthClient(services, config);
        ApiClientSetup.AddAutoApiClient(services, config);
        if (!authFirst) AuthClientSetup.AddAutoAuthClient(services, config);
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        Assert.Same(provider.GetRequiredService<GeneratedConnection>(), provider.GetRequiredService<ISseClientConnection>());
        Assert.NotNull(provider.GetRequiredService<IClientAuthenticatedHttpClient>());
        Assert.NotEmpty(provider.GetServices<IHostedService>());
    }
}
