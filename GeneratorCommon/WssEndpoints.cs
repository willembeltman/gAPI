using Microsoft.CodeAnalysis;
using System;
using System.Linq;

namespace gAPI.GeneratorCommon;

internal static class WssEndpoints
{
    internal static string[] Discover(INamedTypeSymbol[] symbols) => symbols
        .Where(symbol => symbol.TypeKind == TypeKind.Interface &&
            symbol.ContainingAssembly.Name != "gAPI.Core" &&
            symbol.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() is
                "gAPI.Core.Attributes.GenerateApiAttribute" or
                "gAPI.Core.Attributes.GenerateMinimalApiAttribute" or
                "gAPI.Core.Attributes.GenerateHubAttribute"))
        .Select(symbol => symbol.ContainingAssembly.Name)
        .Distinct(StringComparer.Ordinal)
        .OrderBy(name => name, StringComparer.Ordinal)
        .ToArray();

    internal static string NamespaceFor(string name) =>
        string.Join(".", name.Split('.').Select(part =>
        {
            if (part.Length == 0 || !(char.IsLetter(part[0]) || part[0] == '_') ||
                part.Skip(1).Any(c => !char.IsLetterOrDigit(c) && c != '_'))
                throw new InvalidOperationException($"Assembly '{name}' cannot be used as a WebSocket endpoint namespace.");
            return "@" + part;
        }));
}
