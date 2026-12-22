using gAPI.AutoComponent.Interfaces;
using gAPI.CodeGen.Frontend.Helpers;
using gAPI.CodeGen.Frontend.Models.Configs;
using gAPI.CodeGen.Frontend.Models.CrudModels;

namespace gAPI.CodeGen.Frontend.Generators.Razor.Pages.Entity;

public class EditViewGenerator : BaseGenerator
{
    public EditViewGenerator(
        CrudType crudType,
        FrontendConfig config,
        ISharedReference itemDataSource,
        ISharedReference listDataSource,
        ISharedReference baseResponse,
        ISharedReference baseResponseT,
        ISharedReference baseListResponseT,
        ISharedReference iClientAuthenticatedHttpClient,
        ISharedReference formView,
        ISharedReference loaderView,
        ISharedReference errorView,
        ISharedReference redirectToLoginView,
        ImportsGenerator imports,
        DirectoryInfo directory,
        string? @namespace)
    {
        CrudType = crudType;
        Config = config;
        ItemDataSource = itemDataSource;
        ListDataSource = listDataSource;
        BaseResponse = baseResponse;
        BaseResponseT = baseResponseT;
        BaseListResponseT = baseListResponseT;
        IClientAuthenticatedHttpClient = iClientAuthenticatedHttpClient;
        FormView = formView;
        LoaderView = loaderView;
        ErrorView = errorView;
        RedirectToLoginView = redirectToLoginView;
        Imports = imports;

        Directory = directory;
        Namespace = $"{@namespace}.{crudType.Name!.ToMultiple()}";
        Name = "Edit";

        FileName = $"{crudType.Name!.ToMultiple()}\\{Name}.razor";
    }

    public CrudType CrudType { get; }
    public FrontendConfig Config { get; }
    public ISharedReference ItemDataSource { get; }
    public ISharedReference ListDataSource { get; }
    public ISharedReference FormView { get; }
    public ISharedReference BaseResponse { get; }
    public ISharedReference BaseResponseT { get; }
    public ISharedReference BaseListResponseT { get; }
    public ISharedReference IClientAuthenticatedHttpClient { get; }
    public ISharedReference ErrorView { get; }
    public ISharedReference RedirectToLoginView { get; }
    public ISharedReference LoaderView { get; }
    public ImportsGenerator Imports { get; }

    public void GenerateCode()
    {
        if (CrudType.UpdateMethod == null ||
            CrudType.ReadMethod == null ||
            CrudType.Name == null)
            return;

        Imports.Reg(CrudType);
        Imports.Reg(ItemDataSource);
        Imports.Reg(ListDataSource);
        Imports.Reg(LoaderView);
        Imports.Reg(ErrorView);
        Imports.Reg(RedirectToLoginView);
        Imports.Reg(IClientAuthenticatedHttpClient);
        Imports.Reg("Microsoft.AspNetCore.Components");
        Imports.Reg("Microsoft.AspNetCore.Components.Forms");
        Imports.Reg("Microsoft.JSInterop");
        if (Config.UseAutoComponents)
            Imports.Reg("gAPI.Generated.Components");
        else
            Imports.Reg(FormView);

        var entityName = CrudType.Name;
        var keyType = CrudType.KeyProperty.TypeSimpleName;
        var idGetter = "id";
        var paramRouteType = $":{keyType}?";
        var paramType = $"{keyType}?";
        if (paramType == "Guid?")
        {
            paramType = "string?";
            idGetter = $"Guid.TryParse(id, out var guidId) ? guidId : null";
        }
        if (paramType == "string?")
        {
            paramRouteType = "?";
        }

        var clients = CrudType.ForeignItemProperties
            .Where(p => !p.IsStateManaged && !p.IsReadOnly)
            .ToArray();
        var related = new RelatedEditGenerator(CrudType, Config, ListDataSource, Imports);
        var hasListLoads = clients.Length > 0 || !string.IsNullOrWhiteSpace(related.Load);
        var injected = clients.Select(p => p.ListMethod!.Interface).Append(CrudType.UpdateMethod.Interface)
            .Concat(related.Interfaces).DistinctBy(service => service.FullName).ToArray();
        foreach (var service in injected)
            Imports.Reg(service.Namespace);



        Code = $@"@page ""/{entityName.ToLower().ToMultiple()}/edit/{{id{paramRouteType}}}""
@implements IAsyncDisposable{string.Join("", injected.Select(service => $@"
@inject {service.Name} {service.Name.ToCamelCase()}"))}
@inject {IClientAuthenticatedHttpClient.Name} ClientAuthenticatedHttpClient
@inject IJSRuntime JS
@inject NavigationManager NavigationManager

<PageTitle>Edit {entityName}</PageTitle>

<AuthorizeView>
    <Authorized Context=""_"">
        <h3>Edit {entityName}</h3>
        <{LoaderView.Name} Response=""{entityName}?.Response"">
            <EditForm Model=""{entityName}!.Model"" OnValidSubmit=""{entityName}.HandleValidSubmit"">
                <DataAnnotationsValidator />
                <ValidationSummary />
                <{(Config.UseAutoComponents ? "Auto" : "")}{FormView.Name} DataSource=""{entityName}""{string.Join("", clients.Select(p => $@" {p.Name.ToMultiple()}=""{p.Name.ToMultiple()}"""))}{(CrudType.ForeignItemProperties.Any(p => p.IsImmutable) ? $@" HideColumns=""{string.Join(", ", CrudType.ForeignItemProperties
                .Where(p => p.IsImmutable)
                .Select(p => p.Name))}""" : "")} />
                <{ErrorView.Name} Response=""{entityName}.StatusResponse"" />
                <button id=""save"" class=""btn btn-primary"" type=""submit"">💾 Save</button>
                <button id=""cancel"" class=""btn btn-secondary ms-2"" @onclick=""{entityName}.Cancel"">Cancel</button>
            </EditForm>{related.Markup}
        </{LoaderView.Name}>
    </Authorized>
    <NotAuthorized>
        <{RedirectToLoginView.Name} />
    </NotAuthorized>
</AuthorizeView>

@code {{
    [Parameter]
    public {paramType} id {{ get; set; }}

    private CancellationTokenSource? Cts;
    private {ItemDataSource.Name}<{entityName}, {keyType}>? {entityName};{string.Join("", clients.Select(p => @$"
    private {ListDataSource.Name}<{p.ForeignKeyType!.Name}, {p.ForeignKeyType.KeyProperty!.TypeSimpleName}>? {p.Name.ToMultiple()};"))}
{related.Fields}

    protected override async Task OnParametersSetAsync()
    {{
        if (Cts != null)
        {{
            await Cts.CancelAsync();
            Cts.Dispose();
        }}

{related.Dispose}
        Cts = new CancellationTokenSource();

        if (await ClientAuthenticatedHttpClient.IsAuthenticatedAsync(Cts.Token) == false || id == null)
        {{
            return;
        }}

        {entityName} = new {ItemDataSource.Name}<{entityName}, {CrudType.KeyProperty.TypeSimpleName}>(
            GetPrimaryKey: e => e.{CrudType.KeyProperty.Name},
            AfterSaveAction: e => NavigationManager.NavigateTo(""/{entityName.ToLower().ToMultiple()}""),
            AfterCancelAction: e => NavigationManager.NavigateTo(""/{entityName.ToLower().ToMultiple()}""),
            Create: {CrudType.UpdateMethod.Interface.Name.ToCamelCase()}.Create,
            Read: {CrudType.UpdateMethod.Interface.Name.ToCamelCase()}.Read,
            Update: {CrudType.UpdateMethod.Interface.Name.ToCamelCase()}.Update,
            Delete: {CrudType.UpdateMethod.Interface.Name.ToCamelCase()}.Delete,
            FileUpdate: {(CrudType.HasIStorageFileDtoInterface && !CrudType.HasIReadonlyStorageFileDtoInterface ? $"{CrudType.UpdateMethod.Interface.Name.ToCamelCase()}.FileUpdate" : "null")},
            FileDelete: {(CrudType.HasIStorageFileDtoInterface && !CrudType.HasIReadonlyStorageFileDtoInterface ? $"{CrudType.UpdateMethod.Interface.Name.ToCamelCase()}.FileDelete" : "null")}
        );
        await {entityName}.LoadModelAsync({idGetter});{(hasListLoads ? @"
        var loadTasks = new List<Task>();" : "")}{string.Join("", clients.Select(p => $@"

        {p.Name.ToMultiple()} = new {ListDataSource.Name}<{p.ForeignKeyType!.Name}, {p.ForeignKeyType.KeyProperty!.TypeSimpleName}>(
            JS,
            StateHasChanged,
            GetPrimaryKey: x => x.{p.ForeignKeyType.KeyProperty.Name},
            List: (int? skip, int? take, string[]? orderBy, CancellationToken ct) => {p.ListMethod!.Interface.Name.ToCamelCase()}.List(skip, take, orderBy, ct),
            SetForeignKey: null,
            AfterSaveAction: null,
            AfterCancelAction: null,
            Create: {p.ListMethod.Interface.Name.ToCamelCase()}.Create,
            Read: {p.ListMethod.Interface.Name.ToCamelCase()}.Read,
            Update: {p.ListMethod.Interface.Name.ToCamelCase()}.Update,
            Delete: {p.ListMethod.Interface.Name.ToCamelCase()}.Delete{DropDownNavigation.SourceArgument(p.ForeignKeyType)}
        );
        loadTasks.Add({p.Name.ToMultiple()}.InitialiseAsync());"))}
        {(string.IsNullOrWhiteSpace(related.Load) ? "" : $@"if ({entityName}.Model is {{ }} relationParent)
        {{
            var parentKey = relationParent.{CrudType.KeyProperty.Name};
{related.Load}
        }}")}{(hasListLoads ? @"
        await Task.WhenAll(loadTasks);" : "")}
    }}

    public async ValueTask DisposeAsync()
    {{
        if (Cts != null)
        {{
            await Cts.CancelAsync();
            Cts.Dispose();
        }}
{related.Dispose}
        if ({entityName} != null) 
            await {entityName}.DisposeAsync();{string.Join("", clients.Select(p => $@"
        if ({p.Name.ToMultiple()} != null) 
            await {p.Name.ToMultiple()}.DisposeAsync();"))}
    }}
}}";


    }
}
