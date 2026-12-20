using gAPI.AutoApi.Client.Generators;
using gAPI.AutoApi.Client.Generators.ClientConnection;
using gAPI.AutoApi.Client.Generators.ClientConnectionHostedService;
using gAPI.AutoApi.Client.Generators.Clients;
using gAPI.AutoApi.Client.Generators.Forms;
using gAPI.AutoApi.Client.Generators.Startup;
using gAPI.AutoApi.Client.Models;
using gAPI.AutoSerializer;
using gAPI.AutoSerializer.Generators;
using Microsoft.CodeAnalysis;
using gAPI.GeneratorCommon;
using Microsoft.CodeAnalysis.Text;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace gAPI.AutoApi.Client;

public class Generator
{
    public Generator(
        ServiceContext serviceContext,
        SharedReferences sharedReferences,
        CustomObject[] customSpanSerializers,
        CustomObjectMethod[] customComparers,
        CustomObjectMethod[] customCreateCopys,
        CustomObjectMethod[] customMultipartFormDataContents,
        string? endpoint = null)
    {
        Endpoint = endpoint;
        GeneratedNamespace = endpoint == null ? "gAPI.Generated" : WssEndpoints.NamespaceFor(endpoint) + ".Http";
        ServiceContext = serviceContext;
        SharedReferences = sharedReferences;

        CustomSpanSerializers = customSpanSerializers;
        CustomComparers = customComparers;
        CustomCreateCopys = customCreateCopys;
        CustomMultipartFormDataContentSerializers = customMultipartFormDataContents;

        FormFile = new FormFileGenerator(this);
        IsFormFileExtension = new FormFileExtensionGenerator(this);
        Clients = ServiceContext.ApiInterfaces
            .Concat(ServiceContext.MinimalApiInterfaces)
            .Select(service => new ApiClientGenerator(this, service))
            .ToArray();
        AddAutoClientServices = new AddAutoApiClientExtensionGenerator(this);

        ClientConnectionHostedService = new ClientConnectionHostedServiceGenerator(this);
        HostedHubServices = new HostedHubServicesGenerator(this);

        ClientConnection = new ClientConnectionGenerator(this);
        IClientConnection = new IClientConnectionGenerator(this);

        ClientConnection = new ClientConnectionGenerator(this);
        IClientConnection = new IClientConnectionGenerator(this);

        //StateParser = new StateParserGenerator(this);
        //IAuthenticatedHttpClient = new IAuthenticatedHttpClientGenerator(this);
        //AuthenticatedHttpClient = new AuthenticatedHttpClientGenerator(this);
    }

    public const string SharedSerializerNamespace = "gAPI.Generated.ApiEndpointSerializers";
    public string? Endpoint { get; }
    public string GeneratedNamespace { get; }
    private string SourcePath(string path) => Endpoint == null ? path : Endpoint + "/" + path;
    public ServiceContext ServiceContext { get; }
    public SharedReferences SharedReferences { get; }
    public CustomObject[] CustomSpanSerializers { get; }
    public CustomObjectMethod[] CustomComparers { get; }
    public CustomObjectMethod[] CustomCreateCopys { get; }
    public CustomObjectMethod[] CustomMultipartFormDataContentSerializers { get; }

    public FormFileGenerator FormFile { get; }
    public FormFileExtensionGenerator IsFormFileExtension { get; }
    public ApiClientGenerator[] Clients { get; }
    public AddAutoApiClientExtensionGenerator AddAutoClientServices { get; }
    public ClientConnectionHostedServiceGenerator ClientConnectionHostedService { get; }
    public HostedHubServicesGenerator HostedHubServices { get; }
    public ClientConnectionGenerator ClientConnection { get; }
    public IClientConnectionGenerator IClientConnection { get; }

    //public StateParserGenerator StateParser { get; }
    //public IAuthenticatedHttpClientGenerator IAuthenticatedHttpClient { get; }
    //public AuthenticatedHttpClientGenerator AuthenticatedHttpClient { get; }

    private readonly HashSet<ITypeSymbol> ReportedWireRecords = new(SymbolEqualityComparer.Default);

    public void Generate(SourceProductionContext spc)
    {
        GenerateItem(spc, ClientConnectionHostedService);
        GenerateItem(spc, HostedHubServices);

        if (Endpoint == null) GenerateFormFiles(spc);

        foreach (var client in Clients)
        {
            client.GenerateCode();
            var clientFullName = Path.Combine(client.Directory, client.FileName);
            spc.AddSource(SourcePath(clientFullName), SourceText.From(client.Code, Encoding.UTF8));
        }

        AddAutoClientServices.GenerateCode();
        var addAutoClientServicesFullName = Path.Combine(AddAutoClientServices.Directory, AddAutoClientServices.FileName);
        spc.AddSource(SourcePath(addAutoClientServicesFullName), SourceText.From(AddAutoClientServices.Code, Encoding.UTF8));

        if (Endpoint == null)
            GenerateLegacySerializers(spc);

        ClientConnection.GenerateCode();
        spc.AddSource(SourcePath(Path.Combine(ClientConnection.Directory, ClientConnection.FileName)), SourceText.From(ClientConnection.Code, Encoding.UTF8));

        IClientConnection.GenerateCode();
        spc.AddSource(SourcePath(Path.Combine(IClientConnection.Directory, IClientConnection.FileName)), SourceText.From(IClientConnection.Code, Encoding.UTF8));

        //GenerateItem(spc, StateParser);

        //if (SharedReferences.IClientAuthenticatedHttpClientImplementation == null)
        //{
        //    GenerateItem(spc, IAuthenticatedHttpClient);
        //    GenerateItem(spc, AuthenticatedHttpClient);
        //}
    }

    private void GenerateLegacySerializers(SourceProductionContext spc)
    {
        HashSet<string> added = [];

        foreach (var api in Clients)
        {
            var items = FindAndCreateGenaratorsRecursive.FindAndCreateGenerators(api.NeededSerializers.ToArray(), CustomMultipartFormDataContentSerializers.Select(a => a.Type));
            foreach (var item in items)
            {
                if (added.Add(item.Name))
                {
                    Helper.ReportWireRecordError(item, spc, ReportedWireRecords);
                    var serializerGenerator = new MultipartFormDataContentSerializerGenerator(item, CustomMultipartFormDataContentSerializers);
                    var code = serializerGenerator.Generate();
                    spc.AddSource(
                        SourcePath(serializerGenerator.FileName),
                        SourceText.From(code, Encoding.UTF8));
                }
            }
        }


    }

    public void GenerateEndpointSerializers(SourceProductionContext spc, IReadOnlyList<Generator> endpoints)
    {
        spc.AddSource("EndpointSerializers/Scope.g.cs", SourceText.From(
            $"namespace {SharedSerializerNamespace}; internal static class SharedSerializerScope {{ }}", Encoding.UTF8));
        var types = endpoints.SelectMany(endpoint => endpoint.Clients.SelectMany(client => client.NeededSerializers)).ToArray();
        var names = new HashSet<string>();
        foreach (var type in FindAndCreateGenaratorsRecursive.FindAndCreateGenerators(
            types, CustomMultipartFormDataContentSerializers.Select(serializer => serializer.Type))
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default))
        {
            Helper.ReportWireRecordError(type, spc, ReportedWireRecords);
            var serializer = new MultipartFormDataContentSerializerGenerator(type, CustomMultipartFormDataContentSerializers)
                { Namespace = SharedSerializerNamespace };
            if (!names.Add(serializer.FileName))
                throw new System.InvalidOperationException($"Generated serializer name collision for '{type}' ({serializer.FileName}).");
            spc.AddSource("EndpointSerializers/" + serializer.FileName, SourceText.From(serializer.Generate(), Encoding.UTF8));
        }
    }

    public void GenerateFormFiles(SourceProductionContext spc)
    {
        FormFile.GenerateCode();
        if (!string.IsNullOrEmpty(FormFile.Code))
        {
            var formFileFullName = Path.Combine(FormFile.Directory, FormFile.FileName);
            spc.AddSource(formFileFullName, SourceText.From(FormFile.Code, Encoding.UTF8));
        }

        IsFormFileExtension.GenerateCode();
        if (!string.IsNullOrEmpty(IsFormFileExtension.Code))
        {
            var toFormFileExtensionFullName = Path.Combine(IsFormFileExtension.Directory, IsFormFileExtension.FileName);
            spc.AddSource(toFormFileExtensionFullName, SourceText.From(IsFormFileExtension.Code, Encoding.UTF8));
        }

    }

    private void GenerateItem(SourceProductionContext spc, _BaseGenerator generator)
    {
        generator.GenerateCode();

        if (!string.IsNullOrEmpty(generator.Code))
        {
            var signalRHubFullName = Path.Combine(generator.Directory, generator.FileName);
            spc.AddSource(SourcePath(signalRHubFullName), SourceText.From(generator.Code, Encoding.UTF8));
        }
    }
}