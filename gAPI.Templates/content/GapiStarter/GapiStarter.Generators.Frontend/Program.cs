using GapiStarter.Shared.Public.Dtos;
using gAPI.CodeGen.Frontend;
using gAPI.CodeGen.Frontend.Models.Configs;

var root = new DirectoryInfo(AppContext.BaseDirectory);
while (!File.Exists(Path.Combine(root.FullName, "GapiStarter.slnx")))
    root = root.Parent ?? throw new InvalidOperationException("Run the generator inside the GapiStarter solution.");

DirectoryInfo Folder(string path) => new(Path.Combine(root.FullName, path));
DirectoryInfo? OptionalFolder(string path) => Folder(path).Exists ? Folder(path) : null;

var config = new FrontendConfig(
    Assemblies: [
        typeof(gAPI.Core.Interfaces.IAccountServiceApi).Assembly,
        typeof(gAPI.Core.Client.Razor.FormFile).Assembly,
        typeof(WeatherDto).Assembly,
        typeof(GapiStarter.App.Razor.Layout.MainLayout).Assembly
    ],
    BaseNamespaces: ["GapiStarter"],

    RootDirectory: Folder("GapiStarter.App.Razor"),
    RootNamespace: "GapiStarter.App.Razor",
    BlazorMauiDirectory: OptionalFolder("GapiStarter.App.Blazor.Maui"),
    BlazorMauiNamespace: "GapiStarter.App.Blazor.Maui",
    BlazorWebassemblyDirectory: OptionalFolder("GapiStarter.App.Blazor.WebAssembly"),
    BlazorWebassemblyServiceNamespace: "GapiStarter.App.Blazor.WebAssembly",

    LayoutDirectory: Folder("GapiStarter.App.Razor/Layout"),
    LayoutNamespace: "GapiStarter.App.Razor.Layout",
    PagesDirectory: Folder("GapiStarter.App.Razor/Pages"),
    PagesNamespace: "GapiStarter.App.Razor.Pages",
    ComponentsDirectory: Folder("GapiStarter.App.Razor/Components"),
    ComponentsNamespace: "GapiStarter.App.Razor.Components",

    UseAutoComponents: true,
    GenerateIsPage: false,
    GenerateComponents: false,
    GenerateNavigation: false, // The AutoPages analyzer already generates navigation.
    OverwritePages: true,
    OverwriteComponents: true,
    OverwriteImports: false);

new FrontendGenerator(config).Run();
