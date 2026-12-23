using gAPI.AutoApi.Server.Helpers;
using Microsoft.CodeAnalysis;

namespace gAPI.AutoApi.Server.Models;

public class SharedReferences
{

    public SharedReferences(INamedTypeSymbol[] allSymbols)
    {
        AuthenticationInitializeResult = SharedReferenceFinder.Find("gAPI.Core.Server.Authentication.AuthenticationInitializeResult", allSymbols);
        AuthServer_Middleware = SharedReferenceFinder.TryFindStart("gAPI.Core.Server.AuthenticationMiddleware", allSymbols);
        BaseResponse = SharedReferenceFinder.Find("gAPI.Core.Dtos.BaseResponse", allSymbols);
        
        CancellationTokenSourceDispose = SharedReferenceFinder.Find("gAPI.Core.Helpers.CancellationTokenSourceDispose", allSymbols);

        SendRequestDoneClientDto = SharedReferenceFinder.Find("gAPI.Core.Dtos.SendRequestDoneClientDto", allSymbols);
        InvokeRequestDoneClientDto = SharedReferenceFinder.Find("gAPI.Core.Dtos.InvokeRequestDoneClientDto", allSymbols);
        StreamingRequestClientDto = SharedReferenceFinder.Find("gAPI.Core.Dtos.StreamingRequestClientDto", allSymbols);
        StreamingResponseClientDto = SharedReferenceFinder.Find("gAPI.Core.Dtos.StreamingResponseClientDto", allSymbols);
        InvokeRequestAckClientDto = SharedReferenceFinder.Find("gAPI.Core.Dtos.InvokeRequestAckClientDto", allSymbols);
        RoutingDto = SharedReferenceFinder.Find("gAPI.Core.Dtos.RoutingDto", allSymbols);


        IsHubProxyAttribute = SharedReferenceFinder.Find("gAPI.Core.Attributes.IsHubProxyAttribute", allSymbols);
        RedisBackplane = SharedReferenceFinder.TryFind("gAPI.Core.Backplane.Redis.RedisBackplaneExtensions", allSymbols);
        RabbitMQBackplane = SharedReferenceFinder.TryFind("gAPI.Core.Backplane.RabbitMQ.RabbitMQBackplaneExtensions", allSymbols);
        AzureServiceBusBackplane = SharedReferenceFinder.TryFind("gAPI.Core.Backplane.AzureServiceBus.AzureServiceBusBackplaneExtensions", allSymbols);
        FabricClient = SharedReferenceFinder.Find("gAPI.Core.Server.Fabric.FabricClient", allSymbols);
        FabricClientHostedService = SharedReferenceFinder.Find("gAPI.Core.Server.Fabric.FabricClientHostedService", allSymbols);
        SseServiceSubscription = SharedReferenceFinder.Find("gAPI.Core.Server.Sse.SseServiceSubscription", allSymbols);
        ServiceId = SharedReferenceFinder.Find("gAPI.Core.Ids.ServiceId", allSymbols);
        ServiceSubscriptionId = SharedReferenceFinder.Find("gAPI.Core.Ids.ServiceSubscriptionId", allSymbols);
        RequestId = SharedReferenceFinder.Find("gAPI.Core.Ids.RequestId", allSymbols);
        ServiceMethodId = SharedReferenceFinder.Find("gAPI.Core.Ids.ServiceMethodId", allSymbols);
        UserId = SharedReferenceFinder.Find("gAPI.Core.Ids.UserId", allSymbols);
        SessionId = SharedReferenceFinder.Find("gAPI.Core.Ids.SessionId", allSymbols);
        ServerConfig = SharedReferenceFinder.Find("gAPI.Core.Server.Config.ServerConfig", allSymbols);
        IServerAuthenticationService = SharedReferenceFinder.Find("gAPI.Core.Server.Interfaces.IServerAuthenticationService", allSymbols);
        ServiceSubscriptionCollection = SharedReferenceFinder.Find("gAPI.Core.Server.Collections.ServiceSubscriptionCollection", allSymbols);
        ServerConnectionCollection = SharedReferenceFinder.Find("gAPI.Core.Server.Collections.ServerConnectionCollection", allSymbols);
        SessionCache = SharedReferenceFinder.Find("gAPI.Core.Server.Collections.SessionCache", allSymbols);
        StreamingCache = SharedReferenceFinder.Find("gAPI.Core.Server.Collections.StreamingCache", allSymbols);
        AuthenticationOptions = SharedReferenceFinder.Find("gAPI.Core.Server.Authentication.AuthenticationOptions", allSymbols);
    }

    public SharedReference AuthenticationInitializeResult { get; }
    public SharedReference? AuthServer_Middleware { get; }
    public SharedReference BaseResponse { get; }
    public SharedReference CancellationTokenSourceDispose { get; }
    public SharedReference SendRequestDoneClientDto { get; }
    public SharedReference InvokeRequestDoneClientDto { get; }
    public SharedReference IsHubProxyAttribute { get; }
    public SharedReference? RedisBackplane { get; }
    public SharedReference? RabbitMQBackplane { get; }
    public SharedReference? AzureServiceBusBackplane { get; }
    public SharedReference FabricClient { get; }
    public SharedReference FabricClientHostedService { get; }
    public SharedReference ServiceSubscriptionCollection { get; }
    public SharedReference ServerConnectionCollection { get; }
    public SharedReference SseServiceSubscription { get; }
    public SharedReference ServiceId { get; }
    public SharedReference ServiceSubscriptionId { get; }
    public SharedReference RequestId { get; }
    public SharedReference ServiceMethodId { get; }
    public SharedReference UserId { get; }
    public SharedReference SessionId { get; }
    public SharedReference IServerAuthenticationService { get; }
    public SharedReference ServerConfig { get; }
    public SharedReference SessionCache { get; }
    public SharedReference StreamingCache { get; }
    public SharedReference AuthenticationOptions { get; }
    public SharedReference StreamingResponseClientDto { get; }
    public SharedReference StreamingRequestClientDto { get; }
    public SharedReference InvokeRequestAckClientDto { get; }
    public SharedReference RoutingDto { get; }
}