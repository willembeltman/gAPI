using GapiStarter.Api.Data.Entities;
using gAPI.CodeGen.Backend;
using gAPI.CodeGen.Backend.Models.Config;

var root = new DirectoryInfo(AppContext.BaseDirectory);
while (!File.Exists(Path.Combine(root.FullName, "GapiStarter.slnx")))
    root = root.Parent ?? throw new InvalidOperationException("Run the generator inside the GapiStarter solution.");

DirectoryInfo Folder(string path) => new(Path.Combine(root.FullName, path));

var config = new BackendConfig(
    DbContextType: typeof(ApplicationDbContext),

    Shared_DtosDirectory: Folder("GapiStarter.Shared.Public/Dtos"),
    Shared_DtosNamespace: "GapiStarter.Shared.Public.Dtos",
    Shared_DtosEnd: "",

    Shared_StateDtosDirectory: Folder("GapiStarter.Shared.Public/Dtos"),
    Shared_StateDtosNamespace: "GapiStarter.Shared.Public.Dtos",
    Shared_StateDtoName: "State",

    Shared_CrudInterfacesDirectory: Folder("GapiStarter.Shared.Public/Interfaces/Data"),
    Shared_CrudInterfacesNamespace: "GapiStarter.Shared.Public.Interfaces.Data",
    Shared_CrudInterfacesEnd: "Api",

    Core_CrudUseCasesDirectory: Folder("GapiStarter.Api/Data/UseCases"),
    Core_CrudUseCasesNamespace: "GapiStarter.Api.Data.UseCases",
    Core_CrudUseCasesEnd: "UseCase",

    Core_CrudMappingsDirectory: Folder("GapiStarter.Api/Data/Generated/Mappings"),
    Core_CrudMappingsNamespace: "GapiStarter.Api.Data.Generated.Mappings",
    Core_CrudMappingsEnd: "Mapping",

    Core_CrudServicesDirectory: Folder("GapiStarter.Api/Data/Generated/Services"),
    Core_CrudServicesNamespace: "GapiStarter.Api.Data.Generated.Services",
    Core_CrudServicesEnd: "Api",

    Core_StateMappingDirectory: Folder("GapiStarter.Api/Data/Custom/Mappings"),
    Core_StateMappingNamespace: "GapiStarter.Api.Data.Custom.Mappings",
    Core_StateMappingBegin: "State",
    Core_StateMappingEnd: "",
    Core_StateMappingName: "StateMapping",

    Extensions_Directory: Folder("GapiStarter.Api/Data/Extensions"),
    Extensions_Namespace: "GapiStarter.Api.Data.Extensions",

    OverwriteServices: true,
    OverwriteServiceInterfaces: true,
    OverwriteMappers: true,
    OverwriteStateMapping: false,
    OverwriteUseCases: false);

new BackendGenerator(config).Run();
