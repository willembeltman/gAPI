using gAPI.AutoWss.Server.Helpers;
using Microsoft.CodeAnalysis;
using System.Collections.Generic;
using System.Linq;

namespace gAPI.AutoWss.Server.Models;

public class SharedReferences
{
    public SharedReferences(ServiceContext serviceContext, INamedTypeSymbol[] allSymbols)
    {
        AuthenticationInitializeResult = SharedReferenceFinder.Find("gAPI.Core.Server.Authentication.AuthenticationInitializeResult", allSymbols);
        AuthenticationHeaders = SharedReferenceFinder.Find("gAPI.Core.Server.Authentication.AuthenticationHeaders", allSymbols);

        FabricClientHostedService = SharedReferenceFinder.Find("gAPI.Core.Server.Fabric.FabricClientHostedService", allSymbols);
        RedisBackplane = SharedReferenceFinder.TryFind("gAPI.Core.Backplane.Redis.RedisBackplaneExtensions", allSymbols);
        RabbitMQBackplane = SharedReferenceFinder.TryFind("gAPI.Core.Backplane.RabbitMQ.RabbitMQBackplaneExtensions", allSymbols);
        AzureServiceBusBackplane = SharedReferenceFinder.TryFind("gAPI.Core.Backplane.AzureServiceBus.AzureServiceBusBackplaneExtensions", allSymbols);
        FabricClient = SharedReferenceFinder.Find("gAPI.Core.Server.Fabric.FabricClient", allSymbols);
        IsHubProxyAttribute = SharedReferenceFinder.Find("gAPI.Core.Attributes.IsHubProxyAttribute", allSymbols);
        IsApiProxyAttribute = SharedReferenceFinder.Find("gAPI.Core.Attributes.IsApiProxyAttribute", allSymbols);

        ServiceId = SharedReferenceFinder.Find("gAPI.Core.Ids.ServiceId", allSymbols);
        ServiceMethodId = SharedReferenceFinder.Find("gAPI.Core.Ids.ServiceMethodId", allSymbols);
        UserId = SharedReferenceFinder.Find("gAPI.Core.Ids.UserId", allSymbols);
        SessionId = SharedReferenceFinder.Find("gAPI.Core.Ids.SessionId", allSymbols);
        RequestId = SharedReferenceFinder.Find("gAPI.Core.Ids.RequestId", allSymbols);

        ServerConfig = SharedReferenceFinder.Find("gAPI.Core.Server.Config.ServerConfig", allSymbols);
        RoutingDto = SharedReferenceFinder.Find("gAPI.Core.Dtos.RoutingDto", allSymbols);
        SendRequestDto = SharedReferenceFinder.Find("gAPI.Core.Dtos.SendRequestDto", allSymbols);
        InvokeRequestDto = SharedReferenceFinder.Find("gAPI.Core.Dtos.InvokeRequestDto", allSymbols);
        StreamingResponseDto = SharedReferenceFinder.Find("gAPI.Core.Dtos.StreamingResponseDto", allSymbols);
        InvokeRequestAckDto = SharedReferenceFinder.Find("gAPI.Core.Dtos.InvokeRequestAckDto", allSymbols);

        SessionCacheCleaner = SharedReferenceFinder.Find("gAPI.Core.Server.Collections.SessionCacheCleaner", allSymbols);
        IServerAuthenticationService = SharedReferenceFinder.Find("gAPI.Core.Server.Interfaces.IServerAuthenticationService", allSymbols);

        //IServiceRouter = SharedReferenceFinder.Find("gAPI.Core.Server.Interfaces.IServiceRouter", allSymbols);
        //OwnServiceRouter = SharedReferenceFinder.TryFindByInterface(IServiceRouter, allSymbols);

        CancellationTokenSourceDispose = SharedReferenceFinder.Find("gAPI.Core.Helpers.CancellationTokenSourceDispose", allSymbols);


        ServiceSubscriptionCollection = SharedReferenceFinder.Find("gAPI.Core.Server.Collections.ServiceSubscriptionCollection", allSymbols);
        ServerConnectionCollection = SharedReferenceFinder.Find("gAPI.Core.Server.Collections.ServerConnectionCollection", allSymbols);
        SessionCache = SharedReferenceFinder.Find("gAPI.Core.Server.Collections.SessionCache", allSymbols);
        StreamingCache = SharedReferenceFinder.Find("gAPI.Core.Server.Collections.StreamingCache", allSymbols);

        AuthStateDto = SharedReferenceFinder.Find("gAPI.Core.Dtos.AuthStateDto", allSymbols);
        AuthenticationOptions = SharedReferenceFinder.Find("gAPI.Core.Server.Authentication.AuthenticationOptions", allSymbols);
        AuthenticationMiddleware = SharedReferenceFinder.Find("gAPI.Core.Server.Authentication.AuthenticationMiddleware", allSymbols);
        WssServerConnection = SharedReferenceFinder.Find("gAPI.Core.Server.Wss.WssServerConnection", allSymbols);

        OwnServerConnection = SharedReferenceFinder.TryFindByBaseType(WssServerConnection, allSymbols);

        OwnHubs = serviceContext.HubInterfaces
            .Select(a => new { Interface = a, Implementation = SharedReferenceFinder.TryFindByInterface(a, allSymbols) })
            .Where(a => a.Implementation != null)
            .ToDictionary(a => a.Interface, a => a.Implementation!);

    }

    public SharedReference FabricClientHostedService { get; }
    public SharedReference? RedisBackplane { get; }
    public SharedReference? RabbitMQBackplane { get; }
    public SharedReference? AzureServiceBusBackplane { get; }
    public SharedReference FabricClient { get; }
    public SharedReference IsHubProxyAttribute { get; }
    public SharedReference IsApiProxyAttribute { get; }
    public SharedReference ServiceSubscriptionCollection { get; }
    public SharedReference ServiceId { get; }
    public SharedReference ServiceMethodId { get; }
    public SharedReference UserId { get; }
    public SharedReference SessionId { get; }
    public SharedReference RequestId { get; }
    public SharedReference InvokeRequestDto { get; }
    public SharedReference StreamingResponseDto { get; }
    public SharedReference IServerAuthenticationService { get; }
    public SharedReference CancellationTokenSourceDispose { get; }
    public SharedReference AuthenticationInitializeResult { get; }
    public SharedReference AuthenticationHeaders { get; }
    public SharedReference SendRequestDto { get; }
    public SharedReference ServerConfig { get; }
    public SharedReference RoutingDto { get; }
    public SharedReference ServerConnectionCollection { get; }
    public SharedReference SessionCache { get; }
    public SharedReference StreamingCache { get; }
    public SharedReference AuthStateDto { get; }
    public SharedReference AuthenticationOptions { get; }
    public SharedReference InvokeRequestAckDto { get; }
    public SharedReference SessionCacheCleaner { get; }
    public SharedReference AuthenticationMiddleware { get; }
    public SharedReference WssServerConnection { get; }
    public SharedReference? OwnServerConnection { get; }
    public Dictionary<Interface, SharedReference> OwnHubs { get; }
}