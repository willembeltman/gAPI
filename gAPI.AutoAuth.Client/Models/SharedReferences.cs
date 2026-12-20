using gAPI.AutoAuth.Client.Helpers;
using Microsoft.CodeAnalysis;
using System;
using System.Linq;

namespace gAPI.AutoAuth.Client.Models;

public class SharedReferences
{
    public SharedReferences(INamedTypeSymbol[] allSymbols, string? endpoint = null)
    {
        SessionId = SharedReferenceFinder.Find("gAPI.Core.Ids.SessionId", allSymbols);
        UserId = SharedReferenceFinder.Find("gAPI.Core.Ids.UserId", allSymbols);
        InvokeRequestAckDto = SharedReferenceFinder.Find("gAPI.Core.Dtos.InvokeRequestAckDto", allSymbols);
        InvokeRequestAckDto = SharedReferenceFinder.Find("gAPI.Core.Dtos.InvokeRequestAckDto", allSymbols);
        ClientConfig = SharedReferenceFinder.Find("gAPI.Core.Client.Config.ClientConfig", allSymbols);
        IClientAuthenticatedHttpClient = SharedReferenceFinder.Find("gAPI.Core.Client.Interfaces.IClientAuthenticatedHttpClient", allSymbols);
        IWssClientConnection = SharedReferenceFinder.Find("gAPI.Core.Client.Interfaces.IWssClientConnection", allSymbols);
        IUriNavigationManager = SharedReferenceFinder.Find("gAPI.Core.Client.Interfaces.IUriNavigationManager", allSymbols);
        DefaultNavigationManager = SharedReferenceFinder.Find("gAPI.Core.Client.Navigation.DefaultNavigationManager", allSymbols);
        StaticNavigationManager = SharedReferenceFinder.Find("gAPI.Core.Client.Navigation.StaticNavigationManager", allSymbols);
        WithCookiesHandler = SharedReferenceFinder.Find("gAPI.Core.Client.Razor.WithCookiesHandler", allSymbols);
        StateChangedHandler = SharedReferenceFinder.Find("gAPI.Core.Delegates.StateChangedHandler", allSymbols);
        IStateParserT = new SharedReference("gAPI.Core.Interfaces.IStateParser");

        AuthStateDto = SharedReferenceFinder.Find("gAPI.Core.Dtos.AuthStateDto", allSymbols);
        if (endpoint == null)
            StateDto = SharedReferenceFinder.TryFindByBaseType(AuthStateDto, allSymbols);
        else
        {
            var states = allSymbols.Where(t => t.ContainingAssembly.Name == endpoint &&
                    SharedReferenceFinder.InheritsFrom(t, AuthStateDto._NamedTypeSymbol!)).ToArray();
            if (states.Length > 1)
                throw new InvalidOperationException($"Endpoint '{endpoint}' contains multiple auth state DTOs.");
            StateDto = states.Length == 1 ? new SharedReference(states[0]) : null;
        }
        IClientAuthenticatedHttpClientImplementation = SharedReferenceFinder.TryFindByInterface(IClientAuthenticatedHttpClient, allSymbols);

    }

    public SharedReference SessionId { get; }
    public SharedReference UserId { get; }
    public SharedReference InvokeRequestAckDto { get; }
    public SharedReference IClientAuthenticatedHttpClient { get; }
    public SharedReference IWssClientConnection { get; }
    public SharedReference ClientConfig { get; }
    public SharedReference IUriNavigationManager { get; }
    public SharedReference DefaultNavigationManager { get; }
    public SharedReference StaticNavigationManager { get; }
    public SharedReference WithCookiesHandler { get; }
    public SharedReference IStateParserT { get; }
    public SharedReference AuthStateDto { get; }
    public SharedReference? StateDto { get; }
    public SharedReference StateChangedHandler { get; }
    public SharedReference? IClientAuthenticatedHttpClientImplementation { get; }
}