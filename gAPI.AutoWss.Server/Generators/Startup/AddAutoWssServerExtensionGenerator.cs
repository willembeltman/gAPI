using gAPI.AutoWss.Server.Generators.ClientContext;
using gAPI.AutoWss.Server.Generators.Hubs;
using gAPI.AutoWss.Server.Generators.Wss;
using gAPI.AutoWss.Server.Models;
using System.Linq;

namespace gAPI.AutoWss.Server.Generators.Startup;

public class AddAutoWssServerExtensionGenerator : _BaseGenerator
{
    public AddAutoWssServerExtensionGenerator(
        Generator context)
    {
        Context = context;

        Name = "AddAutoWssServerExtension";
        Namespace = "gAPI.Generated";

        Directory = "";
        FileName = $"Startup/{Name}.g.cs";
    }

    public Generator Context { get; }

    public ServerConnection_Generator ServerConnection => Context.ServerConnection;
    public HubClientContext_Generator[] ClientContexts => Context.ClientContexts;
    public IClientContext_Generator IClientContext => Context.IClientContext;
    public ClientContext_Generator ClientContext => Context.ClientContext;

    public SharedReference FabricClientHostedService => Context.SharedReferences.FabricClientHostedService;
    public SharedReference FabricClient => Context.SharedReferences.FabricClient;
    public SharedReference ServiceSubscriptionCollection => Context.SharedReferences.ServiceSubscriptionCollection;
    public SharedReference ServerConfig => Context.SharedReferences.ServerConfig;
    public SharedReference ServerConnectionCollection => Context.SharedReferences.ServerConnectionCollection;
    public SharedReference SessionCache => Context.SharedReferences.SessionCache;
    public SharedReference StreamingCache => Context.SharedReferences.StreamingCache;
    public SharedReference SessionCacheCleaner => Context.SharedReferences.SessionCacheCleaner;

    public override void GenerateCode()
    {
        Reg(ServerConnection);
        Reg(IClientContext);
        Reg(ClientContext);
        Reg(FabricClient);
        Reg(FabricClientHostedService);
        Reg(ServerConfig);
        Reg(ServerConnectionCollection);
        Reg(ServiceSubscriptionCollection);
        Reg(SessionCache);
        Reg(SessionCacheCleaner);
        Reg("Microsoft.AspNetCore.HttpOverrides");
        Reg("Microsoft.AspNetCore.Mvc");
        Reg("Microsoft.Extensions.Primitives");
        Reg("System.Net");
        Reg("Microsoft.AspNetCore.Builder");
        Reg("Microsoft.AspNetCore.Http");
        Reg("Microsoft.Extensions.DependencyInjection");
        Reg("Microsoft.Extensions.Logging");
        Reg("Microsoft.Extensions.Hosting");
        Reg("Microsoft.Extensions.Configuration");
        Reg("gAPI.Core.Server.Extensions");

        foreach (var mini in Context.MinimalApis)
        {
            Reg(mini);
        }

        foreach (var clientHandlerContext in ClientContexts)
        {
            Reg(clientHandlerContext);
            Reg(clientHandlerContext.IClientContext);
        }
        foreach (var @interface in Context.ServiceContext.ApiInterfaces)
        {
            Reg(@interface);
            Reg(@interface.Service);
            foreach (var method in @interface.Methods)
            {
                RegRecursive(method.ResponseType);
                foreach (var arg in method.Arguments)
                {
                    RegRecursive(arg.ParameterType);
                }
            }
        }
        foreach (var @interface in Context.ServiceContext.HubInterfaces)
        {
            Reg(@interface);
            foreach (var method in @interface.Methods)
            {
                RegRecursive(method.ResponseType);
                foreach (var arg in method.Arguments)
                {
                    Reg(arg.ParameterType);
                }
            }
        }
        foreach (var @interface in Context.ServiceContext.MinimalApiInterfaces.Where(a => a.FullName != "gAPI.Core.Interfaces.IAccountServiceApi"))
        {
            Reg(@interface);
            Reg(@interface.Service);
            foreach (var method in @interface.Methods)
            {
                RegRecursive(method.ResponseType);
                foreach (var arg in method.Arguments)
                {
                    Reg(arg.ParameterType);
                }
            }
        }

        foreach (var apiInterface in Context.ServiceContext.ApiInterfaces)
        {
            if (apiInterface.Service == null)
                throw new System.Exception($"Service of {Name} not implemented");
        }

        Reg("Microsoft.Extensions.DependencyInjection.Extensions");
        Reg("gAPI.Core.Server");
        Reg("gAPI.Core.Server.Authentication");

        var backplaneProviders = new[]
        {
            (Name: "Redis", Reference: Context.SharedReferences.RedisBackplane),
            (Name: "RabbitMQ", Reference: Context.SharedReferences.RabbitMQBackplane),
            (Name: "AzureServiceBus", Reference: Context.SharedReferences.AzureServiceBusBackplane)
        }.Where(p => p.Reference != null).ToArray();
        var registerBackplane = $@"
        if (!string.IsNullOrWhiteSpace(config.BackplaneConnectionString))
        {{
            if (!string.IsNullOrWhiteSpace(config.FabricConnectionString))
                throw new System.InvalidOperationException(""Configure only one realtime backplane connection."");
            var selection = global::gAPI.Core.Server.Backplane.ProviderConnectionString.Parse(config.BackplaneConnectionString);
            if (selection.Provider != null && config.BackplaneProvider != null &&
                !string.Equals(selection.Provider, config.BackplaneProvider, System.StringComparison.OrdinalIgnoreCase))
                throw new System.InvalidOperationException(""Conflicting backplane providers."");
            if (selection.Cluster != null && config.BackplaneClusterName != null && selection.Cluster != config.BackplaneClusterName)
                throw new System.InvalidOperationException(""Conflicting backplane cluster names."");
            var provider = selection.Provider ?? config.BackplaneProvider ?? ""Fabric"";
            config = config with
            {{
                BackplaneConnectionString = selection.ConnectionString,
                BackplaneProvider = provider,
                BackplaneClusterName = selection.Cluster ?? config.BackplaneClusterName
            }};
            switch (provider.ToLowerInvariant())
            {{
                case ""fabric"":
                    config = config with {{ FabricConnectionString = selection.ConnectionString }};
                    break;
{string.Join("", backplaneProviders.Select(p => $@"
                case ""{p.Name.ToLowerInvariant()}"":
                    global::{p.Reference!.FullName}.Add{p.Name}Backplane(services, selection.ConnectionString!,
                        config.BackplaneClusterName ?? throw new System.InvalidOperationException(""Backplane cluster name is required.""));
                    break;"))}
                default:
                    throw new System.InvalidOperationException($""Unknown or unreferenced backplane provider: {{provider}}"");
            }}
        }}
        else if (!string.IsNullOrWhiteSpace(config.BackplaneProvider) &&
            (!string.Equals(config.BackplaneProvider, ""Fabric"", System.StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(config.FabricConnectionString)))
            throw new System.InvalidOperationException(""BackplaneConnection is required for the selected provider."");";


        Code = $@"{GetNamespacesCode()}
// <auto-generated />
#nullable enable
namespace {Namespace};

public static class {Name}
{{
    public static IServiceCollection AddAutoWssServer(
        this IServiceCollection services,
        IConfigurationManager configuration,
        TimeProvider? dateTime = null)
    {{
        var config = configuration.CreateServerConfig();
        return AddAutoWssServer(
            services, 
            config,
            dateTime);
    }}

    public static IServiceCollection AddAutoWssServer(
        this IServiceCollection services, 
        {ServerConfig} config,
        TimeProvider? dateTime = null)
    {{
{registerBackplane}
        string? fabricConnectionString = config.FabricConnectionString;
        string? frontendUrl = config.FrontendUrl;
        services.AddSingleton(config);
        services.AddSingleton(dateTime ?? TimeProvider.System);

        services.AddLogging(logging =>
        {{
            logging.AddFabricLogger();
        }});

        services.AddHttpContextAccessor();
        if (frontendUrl != null)
        {{
            services.AddCors(options =>
            {{
                options.AddPolicy(""AllowSpecificOrigin"", policy =>
                {{
                    policy
                        .WithOrigins(frontendUrl)
                        .AllowAnyMethod()
                        .AllowAnyHeader()
                        .AllowCredentials()
                        .WithExposedHeaders(""X-SessionId"", ""X-StateData"");
                }});
            }});
        }}
        services.AddScoped<{ServerConnection}>();

        services.AddSingleton<{SessionCache}>();
        services.AddSingleton<{StreamingCache}>();
        services.AddSingleton<{ServiceSubscriptionCollection}>();
        services.AddSingleton<{ServerConnectionCollection}>();
        services.AddSingleton<{FabricClient}>();
        services.AddHostedService<{FabricClientHostedService}>();

        if (fabricConnectionString == null)
        {{
            services.AddHostedService<{SessionCacheCleaner}>();
        }}

        // Hubs
        services.AddSingleton<{IClientContext}, {ClientContext}>();{string.Join("", ClientContexts.Select(a => $@"
        services.AddSingleton<{a.IClientContext.Name}, {a.Name}>();"))}

        // Apis{string.Join("", Context.ServiceContext.ApiInterfaces.Select(apiinterface => $@"
        services.AddScoped<{apiinterface.Name}, {apiinterface.Service.Name}>();"))}

        // Minimal Apis{string.Join("", Context.ServiceContext.MinimalApiInterfaces
            .Where(a => a.FullName != "gAPI.Core.Interfaces.IAccountServiceApi")
            .Select(apiinterface => $@"
        services.AddScoped<{apiinterface.Name}, {apiinterface.Service.Name}>();"))}

        return services;
    }}
}}";

    }
}