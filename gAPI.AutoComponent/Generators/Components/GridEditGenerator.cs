using gAPI.AutoComponent.Helpers;
using gAPI.AutoComponent.Interfaces;
using System.Linq;

namespace gAPI.AutoComponent.Generators.Components;

public class GridEditGenerator : BaseGenerator
{
    public GridEditGenerator(
        ICrudType dto,
        ISharedReference listDataSource,
        IBaseGenerator imports,
        string directory,
        string @namespace)
    {
        CrudType = dto;
        ListDataSource = listDataSource;
        Imports = imports;

        Directory = directory;
        Namespace = @namespace;

        Name = $"{dto.Name}GridEdit";
        FileName = $"{Name}.razor";
    }

    public ICrudType CrudType { get; }
    public bool UseAutoComponents { get; set; }
    public ISharedReference ListDataSource { get; }
    public IBaseGenerator Imports { get; }

    public void GenerateCode()
    {
        Imports.RegRange(
        [
            "Microsoft.AspNetCore.Components",
            "Microsoft.AspNetCore.Components.Forms",
            "Microsoft.AspNetCore.Components.Web",
            "System",
            "System.Collections.Generic",
            "System.Linq",
            "System.Threading.Tasks"
        ]);

        Imports.Reg(CrudType);
        Imports.Reg(ListDataSource);

        var properties = CrudType.Properties
            .Where(p => !p.IsKey && !p.IsForeignName && !p.IsStateManaged && !p.IsImmutable && !p.IsReadOnly)
            .ToArray();
        var foreigns = properties
            .Where(p => p.ForeignKeyType != null && !p.IsStateManaged && !p.IsImmutable && !p.IsReadOnly)
            .ToArray();

        foreach (var p in properties)
        {
            Imports.Reg(p.TypeDigger);
            Imports.Reg(p.ForeignKeyType);
        }

        foreach (var f in foreigns)
        {
            Imports.Reg(f.ForeignKeyType!);
        }

        Code = $@"@if (DataSource?.StatusResponse?.Success == false)
{{
    <div class=""text-danger"">@(DataSource.StatusResponse.Error?.ToString() ?? ""Request failed"")</div>
}}
@if (DataSource != null && DataSource.CanAddRow)
{{
    <button type=""button"" class=""btn btn-outline-primary btn-sm mb-2"" @onclick=""DataSource.AddRow"">+ Add row</button>
}}
@if (DataSource == null || DataSource.Items.Count == 0)
{{
    @if (DataSource == null || DataSource.HasMore)
    {{
        <p><em>@(LoadingText)</em></p>
    }}
    else
    {{
        <p><em>@(NoItemsText)</em></p>
    }}
}}
else
{{
    <div class=""grid-container"" id=""@(Id)""
         style=""width:100%; max-height:400px; overflow:auto;"">
         
        <div class=""grid-row d-none d-md-grid"" style=""@(GridColumns)"">{(CrudType.HasIStorageFileDtoInterface ? @"
            <div class=""grid-header"">File</div>" : "")}{string.Join("", properties.Select(p => $@"
            @if (HideColumnNames.Contains(""{p.Name}"") == false)
            {{
                <div class=""grid-header"">{PropertyLabel.InputText(p, p.Name)}</div>
            }}"))}
            <div class=""grid-header"">Actions</div>
        </div>

        @foreach (var item in DataSource.Items)
        {{
            <EditForm @key=""item"" Model=""item.Model"" OnValidSubmit=""() => DataSource.SaveRowAsync(item)"">
                <DataAnnotationsValidator />
                <div class=""grid-row d-md-grid"" style=""@(GridColumns)"">{(CrudType.HasIStorageFileDtoInterface ? $@"
                    <div class=""grid-cell"">
                        @if (!string.IsNullOrWhiteSpace(item.Model!.StorageFileUrl))
                        {{
                            <div class=""storageFilePreview"">
                                <img src=""@(item.Model!.StorageFileUrl)"" style=""max-width: 100px;"" />
                                <button type=""button"" class=""btn btn-sm btn-link text-danger"" @onclick=""() => DataSource.OnHandleFileRemoved(item)"">❌ Remove</button>
                            </div>
                        }}{(!CrudType.HasIReadonlyStorageFileDtoInterface ? $@"
                        <div class=""storageFile"">
                            <InputFile OnChange=""(e) => DataSource.OnHandleFileSelected(item, e, global::gAPI.Core.Client.Razor.ToFormFileExtension.GetMaxUploadBytes(UploadConfiguration))"" @key=""item.FileInputKey"" />
                            @if (item.FileSelectionError != null)
                            {{
                                <div class=""text-danger"">@item.FileSelectionError</div>
                                <button type=""button"" class=""btn btn-link btn-sm"" @onclick=""() => DataSource.OnCancelFileSelected(item)"">Cancel file</button>
                            }}
                            @if (item.File != null)
                            {{
                                <div class=""storageFileUploadPreview"">
                                    <span>📄 @(item.File.FileName)</span>
                                    <button type=""button"" class=""btn btn-sm btn-link text-danger"" @onclick=""() => DataSource.OnCancelFileSelected(item)"">❌ Remove</button>
                                </div>
                            }}
                        </div>" : "")}
                    </div>" : "")}
                    {string.Join("\r\n                    ", properties.Select(p => GetPropertyCellMarkup(p)))}
                    <div class=""grid-cell"">
                        <div class=""d-flex flex-wrap gap-1 align-items-start"">
                            @if (DataSource.CanSaveRow(item))
                            {{
                                <button type=""submit"" class=""btn btn-primary btn-sm"">Save</button>
                            }}
                            @if (DataSource.CanDeleteRow(item))
                            {{
                                <button type=""button"" class=""btn btn-outline-danger btn-sm"" @onclick=""() => DataSource.DeleteRowAsync(item)"">@(item.NewModelFlag ? ""Cancel"" : ""Delete"")</button>
                            }}
                        </div>
                        @if (item.StatusResponse?.Success == false)
                        {{
                            <div class=""text-danger"">@(item.StatusResponse.Error?.ToString() ?? ""Request failed"")</div>
                        }}
                    </div>
                </div>
            </EditForm>
        }}

        @if (DataSource.HasMore)
        {{
            <div id=""@(DataSource.SentinelId)"" class=""sentinel"">@(LoadingMoreText)</div>
        }}
    </div>
}}

<style>
    .grid-container .grid-row {{
        gap: .5rem;
        border-bottom: 1px solid transparent;
        background: linear-gradient(#ddd, #ddd) left bottom / calc(100% - .5rem) 1px no-repeat;
        padding: .5rem 0;
    }}
    .grid-container .grid-header {{
        font-weight: bold;
        min-width: 0;
        overflow-wrap: anywhere;
    }}
    .grid-container .grid-cell {{
        min-width: 0;
        padding: .25rem 0;
        overflow-wrap: anywhere;
    }}
</style>

@code {{{(CrudType.HasIStorageFileDtoInterface && !CrudType.HasIReadonlyStorageFileDtoInterface ? @"
    [Inject] public global::Microsoft.Extensions.Configuration.IConfiguration UploadConfiguration { get; set; } = default!;" : "")}
    [Parameter, EditorRequired]
    public {ListDataSource.Name}<{CrudType.Name}, {CrudType.KeyProperty.TypeSimpleName}>? DataSource {{ get; set; }}

    {string.Join("\r\n    ", foreigns.Select(f => $@"[Parameter]
    public {ListDataSource.Name}<{f.ForeignKeyType!.Name}, {f.ForeignKeyType!.KeyProperty!.TypeSimpleName}>? {f.Name.ToMultiple()} {{ get; set; }}"))}

    [Parameter] public string Id {{ get; set; }} = $""{CrudType.Name.ToLower()}GridEdit_{{Guid.NewGuid()}}"";
    [Parameter] public string LoadingText {{ get; set; }} = ""Loading, please wait..."";
    [Parameter] public string LoadingMoreText {{ get; set; }} = ""Loading more..."";
    [Parameter] public string NoItemsText {{ get; set; }} = ""No {CrudType.Name.ToMultiple()} to display."";

    private string[] HideColumnNames = [];
    private readonly (string Name, string Width)[] Columns = [{string.Join(", ", properties.Select(p => $@"(""{p.Name}"", ""{GetColumnWidth(p)}"")"))}];
    private string GridColumns => ""grid-template-columns: "" +
        {(CrudType.HasIStorageFileDtoInterface ? @"""minmax(9rem, 12rem) "" + " : "")}string.Join("" "", Columns.Where(column => !HideColumnNames.Contains(column.Name)).Select(column => column.Width)) +
        "" minmax(7rem, 10rem);"";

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
}}";
    }

    private static string GetColumnWidth(ICrudProperty p)
    {
        if (p.ForeignKeyType != null && p.ForeignKeyNameProperty != null) return "minmax(13rem, 2fr)";
        if (p.IsCheckbox) return $"clamp(2.75rem, {p.Title.Length + 1}ch, 5rem)";
        if (p.IsNumber) return "minmax(6rem, 0.5fr)";
        if (p.IsDateTime || p.IsDateTimeOffset) return "minmax(10rem, 0.75fr)";
        if (p.IsEnum) return "minmax(8rem, 1fr)";
        return "minmax(10rem, 1fr)";
    }

    private string GetPropertyCellMarkup(ICrudProperty p)
    {
        var modelPrefix = "item.Model!";

        if (p.ForeignKeyType != null && p.ForeignKeyNameProperty != null)
        {
            var drop = p.PropertyType.IsNullable
                ? $@"@bind-NullableValue=""{modelPrefix}.{p.Name}"" bindtype_NullableValue=""{p.TypeSimpleName}"""
                : $@"@bind-Value=""{modelPrefix}.{p.Name}"" bindtype_Value=""{p.TypeSimpleName}""";

            return $@"@if (HideColumnNames.Contains(""{p.Name}"") == false)
                    {{
                        <div class=""grid-cell"">
                            <span class=""d-md-none fw-bold"">{PropertyLabel.InputText(p, p.Name)}</span>
                            <{(UseAutoComponents ? "Auto" : "")}{p.ForeignKeyType.Name}DropDown 
                                {drop}
                                @bind-ForeignName=""{modelPrefix}.{p.ForeignKeyNameProperty.Name}"" bindtype_ForeignName=""string?"" 
                                DataSource=""{p.Name.ToMultiple()}"" />
                        </div>
                    }}";
        }

        if (p.IsEnum)
        {
            return $@"@if (HideColumnNames.Contains(""{p.Name}"") == false)
                    {{
                        <div class=""grid-cell"">
                            <span class=""d-md-none fw-bold"">{PropertyLabel.InputText(p, p.Name)}</span>
                            <InputSelect @bind-Value=""{modelPrefix}.{p.Name}"" bindtype_Value=""{p.TypeSimpleName}""
                                class=""form-select"">
                                @foreach (var value in Enum.GetValues(typeof({p.TypeDigger.FullName})).Cast<{p.TypeDigger.FullName}>())
                                {{
                                    <option value=""@(value)"">@(value.ToString())</option>
                                }}
                            </InputSelect>
                        </div>
                    }}";
        }


        if (p.IsGuid)
        {
            return $@"@if (!HideColumnNames.Contains(""{p.Name}""))
                    {{
                        <div class=""grid-cell"">
                            <span class=""d-md-none fw-bold"">{PropertyLabel.InputText(p, p.Name)}</span>
                            <input type=""text"" 
                                class=""form-control"" 
                                value=""@({modelPrefix}.{p.Name})"" 
                                bindtype_Value=""{p.TypeSimpleName}"" test=""{p.Name}""
                                @onchange=""@((ChangeEventArgs e) => {{ 
                                    if (Guid.TryParse(e.Value?.ToString(), out var parsedGuid)) 
                                    {{ 
                                        {modelPrefix}.{p.Name} = parsedGuid; 
                                    }} 
                                }})"" />
                        </div>
                    }}";
        }


        var input = p.IsCheckbox ? "InputCheckbox"
                   : p.IsNumber ? "InputNumber"
                   : p.IsDateTime || p.IsDateTimeOffset ? "InputDate"
                   : "InputText";

        return $@"@if (HideColumnNames.Contains(""{p.Name}"") == false)
                    {{
                        <div class=""grid-cell"">
                            <span class=""d-md-none fw-bold"">{PropertyLabel.InputText(p, p.Name)}</span>
                            <{input} @bind-Value=""{modelPrefix}.{p.Name}"" bindtype_Value=""{p.TypeSimpleName}"" class=""{(p.IsCheckbox ? "form-check-input" : "form-control")}"" />
                        </div>
                    }}";
    }

}
