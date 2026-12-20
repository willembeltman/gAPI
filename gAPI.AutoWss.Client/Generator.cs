using gAPI.AutoSerializer;
using gAPI.AutoSerializer.Generators;
using gAPI.AutoWss.Client.Generators;
using gAPI.AutoWss.Client.Generators.ClientConnection;
using gAPI.AutoWss.Client.Generators.ClientConnectionHostedService;
using gAPI.AutoWss.Client.Generators.Clients;
using gAPI.AutoWss.Client.Generators.Controls;
using gAPI.AutoWss.Client.Generators.Hubs;
using gAPI.AutoWss.Client.Generators.Startup;
using gAPI.AutoWss.Client.Models;
using Microsoft.CodeAnalysis;
using gAPI.GeneratorCommon;
using Microsoft.CodeAnalysis.Text;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace gAPI.AutoWss.Client;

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
        GeneratedNamespace = endpoint == null ? "gAPI.Generated" : WssEndpoints.NamespaceFor(endpoint);
        ServiceContext = serviceContext;
        SharedReferences = sharedReferences;
        CustomSpanSerializers = customSpanSerializers;
        CustomComparers = customComparers;
        CustomCreateCopys = customCreateCopys;
        CustomMultipartFormDataContents = customMultipartFormDataContents;

        Apis = ServiceContext.ApiInterfaces
            .Select(a => new ApiClient_Generator(this, a))
            .ToArray();
        MinimalApis = ServiceContext.MinimalApiInterfaces
            .Select(a => new MinimalClientGenerator(this, a, customMultipartFormDataContents))
            .ToArray();
        HubDuds = ServiceContext.HubInterfaces
            .Select(a => new HubDud_Generator(this, a))
            .ToArray();

        ClientConnectionHostedService = new ClientConnectionHostedServiceGenerator(this);
        HostedHubServices = new HostedHubServicesGenerator(this);
        IClientConnection = new IClientConnectionGenerator(this);
        ClientConnection = new ClientConnectionGenerator(this);
        AddAutoWssExtension = new AddAutoWssClientExtensionGenerator(this);
        FormFile = new FormFileGenerator(this);
        FormFileExtension = new FormFileExtensionGenerator(this);
    }
    public const string SharedSerializerNamespace = "gAPI.Generated.WssEndpointSerializers";
    public string? Endpoint { get; }
    public string GeneratedNamespace { get; }
    private string SourcePath(string path) => Endpoint == null ? path : Endpoint + "/" + path;
    public ServiceContext ServiceContext { get; }
    public SharedReferences SharedReferences { get; }
    public CustomObject[] CustomSpanSerializers { get; }
    public CustomObjectMethod[] CustomComparers { get; }
    public CustomObjectMethod[] CustomCreateCopys { get; }
    public CustomObjectMethod[] CustomMultipartFormDataContents { get; }
    public ApiClient_Generator[] Apis { get; }
    public MinimalClientGenerator[] MinimalApis { get; }
    public HubDud_Generator[] HubDuds { get; }
    public ClientConnectionHostedServiceGenerator ClientConnectionHostedService { get; }
    public HostedHubServicesGenerator HostedHubServices { get; }
    public IClientConnectionGenerator IClientConnection { get; }
    public ClientConnectionGenerator ClientConnection { get; }
    public AddAutoWssClientExtensionGenerator AddAutoWssExtension { get; }
    public FormFileGenerator FormFile { get; }
    public FormFileExtensionGenerator FormFileExtension { get; }

    private readonly HashSet<ITypeSymbol> ReportedWireRecords = new(SymbolEqualityComparer.Default);

    public void Generate(SourceProductionContext spc)
    {
        foreach (var api in Apis)
            GenerateItem(spc, api);
        foreach (var api in MinimalApis)
            GenerateItem(spc, api);
        foreach (var dud in HubDuds)
            GenerateItem(spc, dud);

        GenerateItem(spc, ClientConnectionHostedService);
        GenerateItem(spc, HostedHubServices);
        GenerateItem(spc, IClientConnection);
        GenerateItem(spc, ClientConnection);
        GenerateItem(spc, AddAutoWssExtension);
        if (Endpoint == null)
        {
            GenerateFormFiles(spc);
            GenerateSpanSerializers(spc);
            GenerateMultipartSerializers(spc);
        }
    }

    public void GenerateFormFiles(SourceProductionContext spc)
    {
        GenerateItem(spc, FormFile);
        GenerateItem(spc, FormFileExtension);
    }

    public void GenerateEndpointSerializers(SourceProductionContext spc, IReadOnlyList<Generator> endpoints)
    {
        spc.AddSource("EndpointSerializers/Scope.g.cs", SourceText.From(
            $"namespace {SharedSerializerNamespace}; internal static class SharedSerializerScope {{ }}", Encoding.UTF8));
        var spanTypes = endpoints.SelectMany(endpoint => endpoint.Apis.SelectMany(api => api.NeededSpanSerializerTypes)
            .Concat(endpoint.ClientConnection.NeededSpanSerializers)).ToArray();
        var multipartTypes = endpoints.SelectMany(endpoint => endpoint.MinimalApis
            .SelectMany(api => api.NeededMultipartFormSerializerTypes)).ToArray();
        var names = new HashSet<string>();

        foreach (var type in FindAndCreateGenaratorsRecursive.FindAndCreateGenerators(
            spanTypes, CustomSpanSerializers.Select(serializer => serializer.Type))
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default))
        {
            Helper.ReportWireRecordError(type, spc, ReportedWireRecords);
            var generator = new SpanSerializerGenerator(type, CustomSpanSerializers) { Namespace = SharedSerializerNamespace };
            Emit(generator.FileName, generator.Generate(), type);
        }

        foreach (var type in FindAndCreateGenaratorsRecursive.FindAndCreateGenerators(
            multipartTypes, CustomMultipartFormDataContents.Select(serializer => serializer.Type))
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default))
        {
            Helper.ReportWireRecordError(type, spc, ReportedWireRecords);
            var generator = new MultipartFormDataContentSerializerGenerator(type, CustomMultipartFormDataContents)
                { Namespace = SharedSerializerNamespace };
            Emit(generator.FileName, generator.Generate(), type);
        }

        void Emit(string fileName, string code, INamedTypeSymbol type)
        {
            if (!names.Add(fileName))
                throw new System.InvalidOperationException($"Generated serializer name collision for '{type}' ({fileName}).");
            spc.AddSource("EndpointSerializers/" + fileName, SourceText.From(code, Encoding.UTF8));
        }
    }

    private void GenerateSpanSerializers(SourceProductionContext spc)
    {
        var generatedItems = new HashSet<string>();
        var fileNames = new HashSet<string>();

        foreach (var api in Apis)
        {
            var items = FindAndCreateGenaratorsRecursive.FindAndCreateGenerators(
                api.NeededSpanSerializerTypes.ToArray(),
                CustomSpanSerializers.Select(a => a.Type));

            foreach (var item in items)
            {
                var name = item.ToDisplayString();
                if (generatedItems.Contains(name)) continue;
                generatedItems.Add(name);

                Helper.ReportWireRecordError(item, spc, ReportedWireRecords);
                var serializerGenerator = new SpanSerializerGenerator(item, CustomSpanSerializers)
                {
                    Namespace = api.Namespace!
                };
                var code = serializerGenerator.Generate();

                if (fileNames.Contains(serializerGenerator.FileName)) continue;
                fileNames.Add(serializerGenerator.FileName);

                spc.AddSource(
                    SourcePath(serializerGenerator.FileName),
                    SourceText.From(code, Encoding.UTF8));

            }
        }

        var clientConnectionSpanSerializers = FindAndCreateGenaratorsRecursive.FindAndCreateGenerators(
            ClientConnection.NeededSpanSerializers.ToArray(),
            CustomSpanSerializers.Select(a => a.Type));
        foreach (var item in clientConnectionSpanSerializers)
        {
            var name = item.ToDisplayString();
            if (generatedItems.Contains(name)) continue;
            generatedItems.Add(name);

            Helper.ReportWireRecordError(item, spc, ReportedWireRecords);
            var serializerGenerator = new SpanSerializerGenerator(item, CustomSpanSerializers);
            serializerGenerator.Namespace = ClientConnection.Namespace!;
            var code = serializerGenerator.Generate();

            if (fileNames.Contains(serializerGenerator.FileName)) continue;
            fileNames.Add(serializerGenerator.FileName);

            spc.AddSource(
                SourcePath(serializerGenerator.FileName),
                SourceText.From(code, Encoding.UTF8));
        }
    }
    private void GenerateMultipartSerializers(SourceProductionContext spc)
    {
        var generatedItems = new HashSet<string>();
        var fileNames = new HashSet<string>();

        foreach (var api in MinimalApis)
        {
            var items = FindAndCreateGenaratorsRecursive.FindAndCreateGenerators(
                api.NeededMultipartFormSerializerTypes.ToArray(),
                CustomMultipartFormDataContents.Select(a => a.Type));
            foreach (var item in items)
            {
                var name = item.ToDisplayString();
                if (generatedItems.Contains(name)) continue;
                generatedItems.Add(name);

                Helper.ReportWireRecordError(item, spc, ReportedWireRecords);
                var serializerGenerator = new MultipartFormDataContentSerializerGenerator(
                    item,
                    CustomMultipartFormDataContents);
                serializerGenerator.Namespace = api.Namespace!;
                var code = serializerGenerator.Generate();

                if (fileNames.Contains(serializerGenerator.FileName)) continue;
                fileNames.Add(serializerGenerator.FileName);

                spc.AddSource(
                    SourcePath(serializerGenerator.FileName),
                    SourceText.From(code, Encoding.UTF8));
            }
        }
    }

    private void GenerateItem(SourceProductionContext spc, _BaseGenerator generator)
    {
        generator.GenerateCode();

        var signalRHubFullName = Path.Combine(generator.Directory, generator.FileName);
        spc.AddSource(SourcePath(signalRHubFullName), SourceText.From(generator.Code, Encoding.UTF8));
    }
}