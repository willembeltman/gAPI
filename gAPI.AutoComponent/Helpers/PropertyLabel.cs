using gAPI.AutoComponent.Interfaces;
using System.Net;

namespace gAPI.AutoComponent.Helpers;

internal static class PropertyLabel
{
    public static string Text(ICrudProperty property) => Encode(property.Title);

    public static string InputText(ICrudProperty property, string fallback)
    {
        var nameProperty = property.ForeignKeyNameProperty;
        if (nameProperty != null && nameProperty.Title != nameProperty.Name)
            return Encode(nameProperty.Title);
        return Encode(property.Title != property.Name ? property.Title : fallback);
    }

    private static string Encode(string value) => WebUtility.HtmlEncode(value).Replace("@", "&#64;");
}
