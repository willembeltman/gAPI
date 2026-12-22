using gAPI.CodeGen.Frontend.Models.CrudModels;
using System.Text.Json;

namespace gAPI.CodeGen.Frontend.Helpers;

internal static class DropDownNavigation
{
    public static string? ItemBasePath(CrudType? target)
    {
        if (target is null || target.IsHidden)
            return null;

        if (!target.IsPageHidden && target.ReadMethod != null && target.UpdateMethod != null)
            return $"/{target.Name.ToLower().ToMultiple()}/edit";

        // A page-hidden entity can still have an explicit hand-written destination.
        if (target.HasLinks.Length == 1)
        {
            var link = target.HasLinks[0];
            return string.IsNullOrWhiteSpace(link.Action)
                ? $"/{link.Controller.Trim('/')}"
                : $"/{link.Controller.Trim('/')}/{link.Action.Trim('/')}";
        }

        return null;
    }

    public static string SourceArgument(CrudType? target, int indent = 12)
    {
        var path = ItemBasePath(target);
        return path == null ? "" : "," + Environment.NewLine + new string(' ', indent) +
            "ItemBasePath: " + JsonSerializer.Serialize(path);
    }

    public static string TableSourceArgument(CrudType type, string excludedForeignKey, int indent = 12)
    {
        var prefix = new string(' ', indent);
        var links = type.Properties.Where(p => p.Name != excludedForeignKey && p.ForeignKeyNameProperty != null)
            .Select(p => (p.Name, Path: ItemBasePath(p.ForeignKeyType)))
            .Where(p => p.Path != null)
            .ToArray();

        return links.Length == 0 ? "" : "," + Environment.NewLine + prefix + "ForeignItemBasePaths: new Dictionary<string, string>" +
            Environment.NewLine + prefix + "{" +
            string.Concat(links.Select(link => Environment.NewLine + prefix + "    [" + JsonSerializer.Serialize(link.Name) +
                "] = " + JsonSerializer.Serialize(link.Path) + ",")) +
            Environment.NewLine + prefix + "}";
    }
}
