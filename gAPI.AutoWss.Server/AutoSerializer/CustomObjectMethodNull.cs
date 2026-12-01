using Microsoft.CodeAnalysis;

namespace gAPI.AutoSerializer;

public class CustomObjectMethodNull
{
    public ITypeSymbol StaticClass { get; set; } = default!;
    public IMethodSymbol Method { get; set; } = default!;
    public ITypeSymbol? Type { get; set; } = default!;
}
