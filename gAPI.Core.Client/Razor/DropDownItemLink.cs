using System.Globalization;

namespace gAPI.Core.Client.Razor;

public static class DropDownItemLink
{
    public static string? Build<TKey>(string? basePath, TKey? key) where TKey : struct
    {
        if (string.IsNullOrWhiteSpace(basePath) || key is null || EqualityComparer<TKey>.Default.Equals(key.Value, default))
            return null;

        var path = basePath.Trim().TrimEnd('/');
        if (path.Length == 0 || path.StartsWith("//", StringComparison.Ordinal) ||
            path.Contains('\\') || path.Contains(':') || path.Contains('?') || path.Contains('#'))
            return null;

        var value = Convert.ToString(key.Value, CultureInfo.InvariantCulture);
        return string.IsNullOrEmpty(value) ? null : $"{path}/{Uri.EscapeDataString(value)}";
    }
}
