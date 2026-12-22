using gAPI.AutoComponent.Helpers;
using gAPI.AutoComponent.Interfaces;
using System.Linq;

namespace gAPI.AutoComponent.Generators.Components;

public class TableListGenerator : BaseGenerator
{
    public TableListGenerator(
        ICrudType dto,
        ISharedReference itemDataSource,
        ISharedReference listDataSource,
        ISharedReference baseListResponse,
        IBaseGenerator imports,
        string directory,
        string @namespace)
    {
        Dto = dto;
        ItemDataSource = itemDataSource;
        ListDataSource = listDataSource;
        BaseListResponse = baseListResponse;
        Imports = imports;

        Directory = directory;
        Namespace = @namespace;

        Name = $"{dto.Name}TableList";
        FileName = $"{Name}.razor";
    }

    public ICrudType Dto { get; }
    public IBaseGenerator Imports { get; }
    public ISharedReference ItemDataSource { get; }
    public ISharedReference ListDataSource { get; }
    public ISharedReference BaseListResponse { get; }

    public void GenerateCode()
    {
        if (Dto.ListMethod == null) return;

        // Imports
        Imports.RegRange(
        [
            "Microsoft.AspNetCore.Components",
            "System",
            "System.Linq",
            "System.Threading.Tasks",
            "System.Collections.Generic"
        ]);
        Imports.Reg(Dto);
        Imports.Reg(ItemDataSource);
        Imports.Reg(ListDataSource);
        Imports.Reg(BaseListResponse);

        // Genereer dynamisch de kolommen

        // Previous column ordering, retained for comparison.
        // var storageFileProps = Dto.Properties
        // .Where(p => p.IsStorageFileUrlProperty)
        // .ToArray();
        //
        // var orderableProps = Dto.Properties
        // .Where(p => !p.IsStorageFileUrlProperty && p.Name is not ("CanUpdate" or "CanDelete"))// && !p.IsReadOnly) //p.IsName || p.IsForeignName)
        // .OrderByDescending(a => a.IsKey)
        // .ThenByDescending(a => a.IsName)
        // .ThenByDescending(a => a.IsForeignName)
        // .ToArray();
        //
        // var displayProps = storageFileProps.Concat(orderableProps).ToArray();

        var displayProps = Dto.Properties
            .Where(p => p.Name is not ("CanUpdate" or "CanDelete"))
            .ToArray();

        var orderableProps = displayProps
            .Where(p => !p.IsStorageFileUrlProperty)
            .ToArray();



        // Razor code genereren
        Code = $@"@if (DataSource == null || DataSource.Items.Count == 0)
{{
    @if (DataSource == null || DataSource.HasMore == false)
    {{
        <p><em>@(NoItemsText)</em></p>
    }}
    else
    {{
        <p><em>@(LoadingText)</em></p>
    }}
}}
else
{{
    <div>
        <!-- Desktop weergave -->
        <div class=""d-none d-md-block"">
            <table class=""table table-bordered"">
                <thead>
                    <tr>{string.Join("", displayProps.Select(p =>
            {
                if (p.IsStorageFileUrlProperty)
                {
                    return $@"
                        @if (HideColumnNames.Contains(""{p.Name}"") == false)
                        {{
                            <th></th>
                        }}";
                }
                else
                {
                    return $@"
                        @if (HideColumnNames.Contains(""{p.Name}"") == false)
                        {{
                            <th>
                                <a @onclick=""OrderBy{p.Name}Clicked"" id=""orderBy{p.Name}Button"" style=""cursor:pointer;"">
                                    {PropertyLabel.Text(p)}
                                    @if (DataSource.OrderByColumn == ""{p.Name} asc"")
                                    {{
                                        <span>▲</span>
                                    }}
                                    else if (DataSource.OrderByColumn == ""{p.Name} desc"")
                                    {{
                                        <span>▼</span>
                                    }}
                                </a>
                            </th>
                        }}";
                }
            }))}
                        <th style=""width:1%;""></th>
                    </tr>
                </thead>
                <tbody>
                    @foreach (var item in DataSource.Items)
                    {{
                        <tr>{string.Join("", displayProps.Select(p =>
            {
                if (p.IsStorageFileUrlProperty)
                {
                    return $@"
                            @if (HideColumnNames.Contains(""{p.Name}"") == false)
                            {{
                                <td>
                                    @if (!string.IsNullOrWhiteSpace(item.Model!.{p.Name}))
                                    {{
                                        <img src=""@(item.Model!.{p.Name})"" style=""max-height: 32px;"" />
                                    }} 
                                </td>
                            }}";
                }
                else
                {
                    return $@"
                            @if (HideColumnNames.Contains(""{p.Name}"") == false)
                            {{
                                <td>{ItemLinkMarkup.ForeignValue(Dto, p, "                                    ")}</td>
                            }}";
                }
            }))}
                            <td style=""width:1%;"">
                                <div class=""d-flex flex-wrap gap-1 align-items-start"" style=""width:max-content; max-width:min(16rem,25vw);"">
                                    @if (!ReadOnly && item.Model!.CanUpdate && {(!Dto.IsPageHidden).ToString().ToLowerInvariant()})
                                    {{
                                        <a class=""btn btn-sm btn-primary"" href=""/{Dto.Name.ToLower().ToMultiple()}/edit/@(item.Model!.Id)"">✏️</a>
                                    }}
                                    @if (!ReadOnly && item.Model!.CanDelete && {(!Dto.IsPageHidden).ToString().ToLowerInvariant()})
                                    {{
                                        <a class=""btn btn-sm btn-danger"" href=""/{Dto.Name.ToLower().ToMultiple()}/delete/@(item.Model!.Id)"">🗑️</a>
                                    }}{string.Join("", Dto.HasLinks.Select(link => link.Action == null ? $@"   
                                    <a class=""btn btn-sm btn-danger"" href=""/{link.Controller}/@(item.Model!.Id)"">{link.Text}</a>" : $@"   
                                    <a class=""btn btn-sm btn-danger"" href=""/{link.Controller}/{link.Action}/@(item.Model!.Id)"">{link.Text}</a>"))}
                                </div>
                            </td>
                        </tr>
                    }}
                </tbody>
            </table>
        </div>

        <!-- Mobiele weergave -->
        <div class=""d-md-none"">
            <div class=""mb-2 d-flex gap-2 align-items-center"">
                <select @onchange=""DataSource.OrderByChanged"" class=""form-select form-select-sm w-auto"">
                    @if (Nothing__Selected)
                    {{
                        <option value="""" selected>@(EmptyText)</option>
                    }}
                    else
                    {{
                        <option value="""">@(EmptyText)</option>
                    }}

                    {string.Join("", orderableProps.Select(p => $@"
                    @if (HideColumnNames.Contains(""{p.Name}"") == false)
                    {{
                        @if ({p.Name}__Selected)
                        {{
                            <option value=""{p.Name}"" selected>{PropertyLabel.Text(p)}</option>
                        }}
                        else
                        {{
                            <option value=""{p.Name}"">{PropertyLabel.Text(p)}</option>
                        }}
                    }}"))}
                </select>

                @if (!string.IsNullOrEmpty(DataSource.OrderByColumn))
                {{
                    <select @onchange=""DataSource.OrderByDirectionChanged"" class=""form-select form-select-sm w-auto"">
                        @if (DataSource.OrderByDirectionAsc)
                        {{
                            <option value=""false"" selected>@(AscText)</option>
                            <option value=""true"">@(DescText)</option>
                        }}
                        else
                        {{
                            <option value=""false"">@(AscText)</option>
                            <option value=""true"" selected>@(DescText)</option>
                        }}
                    </select>
                }}
            </div>

            <div class=""row row-cols-1 g-2"">
                @foreach (var item in DataSource.Items)
                {{
                    <div class=""col"">
                        <div class=""card shadow-sm"">
                            <div class=""card-body"">
                                <div class=""d-flex flex-column gap-1"">{string.Join("", displayProps.Select(p =>
            {
                if (p.IsStorageFileUrlProperty)
                {
                    return $@"
                                    @if (!string.IsNullOrWhiteSpace(item.Model!.{p.Name}) && 
                                        HideColumnNames.Contains(""{p.Name}"") == false)
                                    {{
                                        <img src=""@(item.Model!.{p.Name})"" class=""img-fluid align-self-start"" style=""max-height: 32px;"" />
                                    }}";
                }
                else
                {
                    return $@"
                                    @if (HideColumnNames.Contains(""{p.Name}"") == false)
                                    {{
                                        <div class=""text-muted text-break"">{ItemLinkMarkup.ForeignValue(Dto, p, "                                        ")}</div>
                                    }}";
                }
            }))}
                                </div>
                                <div class=""mt-2 d-flex flex-wrap gap-1 align-items-start"">
                                    @if (!ReadOnly && item.Model!.CanUpdate && {(!Dto.IsPageHidden).ToString().ToLowerInvariant()})
                                    {{
                                        <a class=""btn btn-sm btn-primary"" href=""/{Dto.Name.ToLower().ToMultiple()}/edit/@(item.Model!.Id)"">@(EditText)</a>
                                    }}
                                    @if (!ReadOnly && item.Model!.CanDelete && {(!Dto.IsPageHidden).ToString().ToLowerInvariant()})
                                    {{
                                        <a class=""btn btn-sm btn-danger"" href=""/{Dto.Name.ToLower().ToMultiple()}/delete/@(item.Model!.Id)"">@(DeleteText)</a>
                                    }}{string.Join("", Dto.HasLinks.Select(link => link.Action == null ? $@"   
                                    <a class=""btn btn-sm btn-danger"" href=""/{link.Controller}/@(item.Model!.Id)"">{link.Text}</a>" : $@"   
                                    <a class=""btn btn-sm btn-danger"" href=""/{link.Controller}/{link.Action}/@(item.Model!.Id)"">{link.Text}</a>"))}
                                </div>
                            </div>
                        </div>
                    </div>
                }}
            </div>
        </div>

        @if (DataSource.HasMore)
        {{
            <div id=""@(DataSource.SentinelId)"" class=""sentinel"">@(LoadingModeText)</div>
        }}
    </div>
}}

@code {{
    [Parameter, EditorRequired]
    public ListDataSource<{Dto.Name}, {Dto.KeyProperty.TypeSimpleName}>? DataSource {{ get; set; }}

    [Parameter] public string Id {{ get; set; }} = $""{Dto.Name.ToLower()}TableList_{{Guid.NewGuid()}}"";
    [Parameter] public bool ReadOnly {{ get; set; }}
    [Parameter] public string EmptyText {{ get; set; }} = ""Order by..."";
    [Parameter] public string AscText {{ get; set; }} = ""▲ asc"";
    [Parameter] public string DescText {{ get; set; }} = ""▼ desc"";
    [Parameter] public string EditText {{ get; set; }} = ""✏️ Edit"";
    [Parameter] public string DeleteText {{ get; set; }} = ""🗑️ Delete"";
    [Parameter] public string LoadingText {{ get; set; }} = ""Loading, please wait..."";
    [Parameter] public string LoadingModeText {{ get; set; }} = ""Loading more..."";
    [Parameter] public string NoItemsText {{ get; set; }} = ""No {Dto.Name.ToMultiple()} to display."";
    
    private string[] HideColumnNames = [];

    [Parameter]
    public string? HideColumns {{ get; set; }}

    protected override void OnParametersSet()
    {{
        HideColumnNames = string.IsNullOrWhiteSpace(HideColumns)
            ? []
            : HideColumns.Split(
                ',',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
              );
    }}

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {{
        if (//!firstRender || 
            DataSource == null)
            return;
        await DataSource.AfterRenderAsync();
    }}

{string.Join("", orderableProps.Select(p => $@"
    private async Task OrderBy{p.Name}Clicked()
    {{ 
        if (DataSource != null)
            await DataSource.OrderByColumnClicked(""{p.Name}"");
    }}"))}

    private bool Nothing__Selected => string.IsNullOrEmpty(DataSource?.OrderByColumn);{string.Join("", orderableProps.Select(p => $@"
    private bool {p.Name}__Selected => DataSource?.OrderByColumn == ""{p.Name}"";"))}
}}";
    }
}
