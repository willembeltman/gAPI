using gAPI.AutoComponent.Interfaces;
using System.Linq;

namespace gAPI.AutoComponent.Helpers;

internal static class ItemLinkMarkup
{
    public const string Icon = @"<svg xmlns=""http://www.w3.org/2000/svg"" width=""16"" height=""16"" viewBox=""0 0 16 16"" fill=""currentColor"" aria-hidden=""true"">
                        <path d=""M8.636 3.5a.5.5 0 0 0 0-1H3.5A1.5 1.5 0 0 0 2 4v8.5A1.5 1.5 0 0 0 3.5 14h8.5a1.5 1.5 0 0 0 1.5-1.5V7.364a.5.5 0 0 0-1 0V12.5a.5.5 0 0 1-.5.5H3.5a.5.5 0 0 1-.5-.5V4a.5.5 0 0 1 .5-.5h5.136z"" />
                        <path d=""M16 .5a.5.5 0 0 0-.5-.5h-5a.5.5 0 0 0 0 1h3.793L6.146 9.146a.5.5 0 1 0 .708.708L15 1.707V5.5a.5.5 0 0 0 1 0v-5z"" />
                    </svg>";

    public static string ForeignValue(ICrudType dto, ICrudProperty property, string indent)
    {
        var foreign = dto.Properties.FirstOrDefault(p => p.ForeignKeyType != null && p.ForeignKeyNameProperty?.Name == property.Name);
        if (foreign?.ForeignKeyType == null)
            return $"@(item.Model!.{property.Name})";

        return $@"<span>@(item.Model!.{property.Name})</span>
{indent}@if (!string.IsNullOrWhiteSpace(item.Model!.{property.Name}) && DataSource.GetForeignItemLink<{foreign.ForeignKeyType.KeyProperty.TypeSimpleName}>(""{foreign.Name}"", item.Model!.{foreign.Name}) is string foreignItemLink)
{indent}{{
{indent}    <a class=""btn btn-link btn-sm flex-shrink-0"" href=""@(foreignItemLink)"" title=""Open linked item"" aria-label=""Open linked item"">
{indent}        {Icon}
{indent}    </a>
{indent}}}";
    }
}
