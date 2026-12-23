using gAPI.AutoApi.Server.Generators.Hubs;
using gAPI.AutoApi.Server.Generators.Sse;
using gAPI.AutoApi.Server.Models;
using System.Collections.Generic;
using System.Linq;

namespace gAPI.AutoApi.Server.Generators.Startup;

public class AddAutoApiServerExtension_Generator : BaseGenerator
{
    public AddAutoApiServerExtension_Generator(Generator context)
    {
        Context = context;

        Directory = "";
        Namespace = "gAPI.Generated";

        Name = "AddAutoApiServerExtension";
        FileName = $"Startup\\{Name}.g.cs";
    }

    public Generator Context { get; }

    public SharedReference IServerAuthenticationService => Context.SharedReferences.IServerAuthenticationService;

    public SharedReference FabricClient => Context.SharedReferences.FabricClient;
    public SharedReference FabricClientHostedService => Context.SharedReferences.FabricClientHostedService;
    public SharedReference ServiceSubscriptionCollection => Context.SharedReferences.ServiceSubscriptionCollection;
    public SharedReference ServerConfig => Context.SharedReferences.ServerConfig;
    public SharedReference? Middleware => Context.SharedReferences.AuthServer_Middleware;


    public IEnumerable<HubClient_Generator> SseServices => Context.SseServices;
    public IClientContext_Generator IClientContext => Context.IClientContext;
    public ClientContext_Generator ClientContext => Context.ClientContext;
    public SharedReference ServiceId => Context.SharedReferences.ServiceId;
    public SharedReference UserId => Context.SharedReferences.UserId;
    public SharedReference SessionId => Context.SharedReferences.SessionId;
    public SharedReference SseServiceSubscription => Context.SharedReferences.SseServiceSubscription;
    public SharedReference SessionCache => Context.SharedReferences.SessionCache;
    public SharedReference AuthenticationOptions => Context.SharedReferences.AuthenticationOptions;
    public SharedReference StreamingCache => Context.SharedReferences.StreamingCache;
    public SharedReference ServerConnectionCollection => Context.SharedReferences.ServerConnectionCollection;

    public override void GenerateCode()
    {

        Reg(IClientContext);
        Reg(ClientContext);
        Reg(ServiceId);
        Reg(UserId);
        Reg(SessionId);
        Reg(SseServiceSubscription);
        Reg(SessionCache);
        Reg(ServerConnectionCollection);
        Reg("Microsoft.AspNetCore.Mvc");
        Reg("Microsoft.AspNetCore.HttpOverrides");
        Reg("Microsoft.AspNetCore.Builder");
        Reg("Microsoft.AspNetCore.Http");
        Reg("Microsoft.Extensions.DependencyInjection");
        Reg("Microsoft.Extensions.Configuration");
        Reg("Microsoft.Extensions.Hosting");
        Reg("Microsoft.Extensions.Logging");
        Reg("Microsoft.AspNetCore.Authentication");
        Reg("Microsoft.AspNetCore.HttpOverrides");
        Reg("Microsoft.AspNetCore.Builder");
        Reg("Microsoft.AspNetCore.Mvc");
        Reg("System.Reflection");
        Reg("System.Globalization");
        Reg("gAPI.Core.Server.Extensions");
        Reg("Microsoft.Extensions.DependencyInjection.Extensions");
        Reg(ServerConfig);
        Reg(FabricClient);
        Reg(ServiceSubscriptionCollection);
        Reg(FabricClientHostedService);

        foreach (var item in Context.ClientContexts)
        {
            Reg(item);
            Reg(item.IClientContext);
        }

        var propertiesCode = "";
        foreach (var controller in Context.Apis.Where(a => a.Interface.FullName != "gAPI.Core.Interfaces.IAccountServiceApi"))
        {
            var service = controller.Service;
            var @interface = controller.Interface;
            Reg(service);
            Reg(@interface);
            propertiesCode += $"        services.AddScoped<{@interface.Name}, {service.Name}>();\r\n";
        }
        foreach (var api in Context.MinimalApis)
        {
            Reg(api);
            Reg(api.Interface);
            Reg(api.Interface.Service);
            if (api.Interface.Service is { } implementation &&
                api.Interface.FullName != "gAPI.Core.Interfaces.IAccountServiceApi")
            {
                Reg("Microsoft.Extensions.DependencyInjection.Extensions");
                propertiesCode += $"        services.TryAddScoped<{api.Interface.Name}, {implementation.Name}>();\r\n";
            }
            foreach (var method in api.Interface.Methods)
            {
                RegRecursive(method.ResponseType);
                foreach (var arg in method.Arguments)
                {
                    Reg(arg.ParameterType);
                }
            }
        }

        var backplaneProviders = new[]
        {
            (Name: "Redis", Reference: Context.SharedReferences.RedisBackplane),
            (Name: "RabbitMQ", Reference: Context.SharedReferences.RabbitMQBackplane),
            (Name: "AzureServiceBus", Reference: Context.SharedReferences.AzureServiceBusBackplane)
        }.Where(p => p.Reference != null).ToArray();
        var registerBackplane = $@"
        if (!string.IsNullOrWhiteSpace(serverConfig.BackplaneConnectionString))
        {{
            if (!string.IsNullOrWhiteSpace(serverConfig.FabricConnectionString))
                throw new System.InvalidOperationException(""Configure only one realtime backplane connection."");
            var selection = global::gAPI.Core.Server.Backplane.ProviderConnectionString.Parse(serverConfig.BackplaneConnectionString);
            if (selection.Provider != null && serverConfig.BackplaneProvider != null &&
                !string.Equals(selection.Provider, serverConfig.BackplaneProvider, System.StringComparison.OrdinalIgnoreCase))
                throw new System.InvalidOperationException(""Conflicting backplane providers."");
            if (selection.Cluster != null && serverConfig.BackplaneClusterName != null && selection.Cluster != serverConfig.BackplaneClusterName)
                throw new System.InvalidOperationException(""Conflicting backplane cluster names."");
            var provider = selection.Provider ?? serverConfig.BackplaneProvider ?? ""Fabric"";
            serverConfig = serverConfig with
            {{
                BackplaneConnectionString = selection.ConnectionString,
                BackplaneProvider = provider,
                BackplaneClusterName = selection.Cluster ?? serverConfig.BackplaneClusterName
            }};
            switch (provider.ToLowerInvariant())
            {{
                case ""fabric"":
                    serverConfig = serverConfig with {{ FabricConnectionString = selection.ConnectionString }};
                    break;
{string.Join("", backplaneProviders.Select(p => $@"
                case ""{p.Name.ToLowerInvariant()}"":
                    global::{p.Reference!.FullName}.Add{p.Name}Backplane(services, selection.ConnectionString!,
                        serverConfig.BackplaneClusterName ?? throw new System.InvalidOperationException(""Backplane cluster name is required.""));
                    break;"))}
                default:
                    throw new System.InvalidOperationException($""Unknown or unreferenced backplane provider: {{provider}}"");
            }}
        }}
        else if (!string.IsNullOrWhiteSpace(serverConfig.BackplaneProvider) &&
            (!string.Equals(serverConfig.BackplaneProvider, ""Fabric"", System.StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(serverConfig.FabricConnectionString)))
            throw new System.InvalidOperationException(""BackplaneConnection is required for the selected provider."");";


        Code = $@"{GetNamespacesCode()}
// <auto-generated />
#nullable enable
namespace {Namespace};

public static class {Name}
{{
    public static IServiceCollection AddAutoApiServer(this IServiceCollection services, IConfigurationManager configuration)
    {{
        var config = configuration.CreateServerConfig();
        return AddAutoApiServer(services, config);
    }}
    public static IServiceCollection AddAutoApiServer(this IServiceCollection services, {ServerConfig} serverConfig)
    {{
{registerBackplane}
        services.AddSingleton(new {AuthenticationOptions.FullName}(false));
        services.AddSingleton(serverConfig);
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;

        services.AddLogging(logging =>
        {{
            logging.AddFabricLogger();
        }});

        services.AddHttpContextAccessor();
        services.AddCors(options =>
        {{
            options.AddPolicy(""AllowSpecificOrigin"", policy =>
            {{
                policy
                    .WithOrigins(serverConfig.FrontendUrl)
                    .AllowAnyMethod()
                    .AllowAnyHeader()
                    .AllowCredentials()
                    .WithExposedHeaders(""X-SessionId"", ""X-StateData"");
            }});
        }});

        var serverConnectionCollection = new {ServerConnectionCollection}();
        services.AddSingleton(serverConnectionCollection);

        var sessionCache = new {SessionCache}();
        services.AddSingleton(sessionCache);

        var streamingCache = new {StreamingCache}();
        services.AddSingleton(streamingCache);

        var serviceSubscriptionCollection = new {ServiceSubscriptionCollection}();
        services.AddSingleton(serviceSubscriptionCollection);

        services.AddSingleton<{FabricClient}>();
        services.AddHostedService<{FabricClientHostedService}>();

{propertiesCode}
        services.AddAuthorization();
        services.AddControllers();

        services.AddSingleton<{IClientContext}, {ClientContext}>();

{string.Join("", Context.ClientContexts.Select(a => $@"
        services.AddSingleton<{a.IClientContext}, {a}>();"))}

        return services;
    }}

    public static WebApplication MapAutoApiServer(this WebApplication app)
    {{
        app.UseForwardedHeaders(new ForwardedHeadersOptions
        {{
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
        }});

        app.UseCors(""AllowSpecificOrigin"");
        app.Use(next => context => global::gAPI.Core.Server.Http.AutoApiFileUploadAttribute.InvokeAsync(context, next));

        // 🔥 State handshake endpoint
        app.MapGet(""/__state"", ([FromHeader(Name = ""X-SessionId"")] string sessionId) => {{ }}).AllowAnonymous();

        // 🔥 Sse endpoint
        app.MapSseEndpoint();

        // 🔥 Minimal api endpoints
{(string.Join("", Context.MinimalApis.Select(Interface => $@"
        app.Map{Interface.Interface.CleanName}Endpoints();")))}

        // 🔥 Controllers
        app.MapControllers();

        return app;
    }}
}}

";

    }
}
