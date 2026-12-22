using Microsoft.CodeAnalysis;
using System;
using System.Collections.Generic;
using System.Linq;

#nullable enable

namespace gAPI.AutoSerializer;

public static class Helper
{
    // --- Helpers ---
    public static uint ComputeFNV1a32(string text)
    {
        const uint fnvOffset = 2166136261;
        const uint fnvPrime = 16777619;

        uint hash = fnvOffset;
        foreach (var c in text)
        {
            hash ^= c;
            hash *= fnvPrime;
        }
        return hash;
    }

    public static IEnumerable<INamedTypeSymbol> GetAllTypes(INamespaceSymbol ns)
    {
        foreach (var type in ns.GetTypeMembers())
            yield return type;

        foreach (var subNs in ns.GetNamespaceMembers())
            foreach (var type in GetAllTypes(subNs))
                yield return type;
    }

    public static bool IsPrimitiveOrKnownType(ITypeSymbol type)
    {
        type = GetUnderlayingAndNullable(type).underlyingType;

        if (type.SpecialType is
            SpecialType.System_Int32 or
            SpecialType.System_Int64 or
            SpecialType.System_Boolean or
            SpecialType.System_Single or
            SpecialType.System_Double or
            SpecialType.System_Decimal or
            SpecialType.System_String)
            return true;

        return type.ToDisplayString() == "System.DateTime"
            || type.ToDisplayString() == "System.DateTimeOffset"
            || type.ToDisplayString() == "System.Guid"
            || type.TypeKind == TypeKind.Enum;
    }

    public static bool HasGenerateSerializerAttribute(INamedTypeSymbol type)
    {
        return type.GetAttributes()
            .Any(a => a.AttributeClass?.ToDisplayString() == "gAPI.Core.Attributes.GenerateSerializerAttribute");
    }

    public static bool HasSerializerReadAttribute(IMethodSymbol method)
    {
        return method.GetAttributes()
            .Any(a => a.AttributeClass?.Name == "IsSerializerReadAttribute");
    }
    public static bool HasSerializerWriteAttribute(IMethodSymbol method)
    {
        return method.GetAttributes()
            .Any(a => a.AttributeClass?.Name == "IsSerializerWriteAttribute");
    }
    public static bool HasSpanSerializerLengthAttribute(IMethodSymbol method)
    {
        return method.GetAttributes()
            .Any(a => a.AttributeClass?.Name == "IsSpanSerializerLengthAttribute");
    }

    public static bool HasSpanSerializerReadAttribute(IMethodSymbol method)
    {
        return method.GetAttributes()
            .Any(a => a.AttributeClass?.Name == "IsSpanSerializerReadAttribute");
    }
    public static bool HasSpanSerializerWriteAttribute(IMethodSymbol method)
    {
        return method.GetAttributes()
            .Any(a => a.AttributeClass?.Name == "IsSpanSerializerWriteAttribute");
    }

    public static bool HasComparerAttribute(IMethodSymbol method)
    {
        return method.GetAttributes()
            .Any(a => a.AttributeClass?.Name == "IsComparerAttribute");
    }
    public static bool HasCreateCopyAttribute(IMethodSymbol method)
    {
        return method.GetAttributes()
            .Any(a => a.AttributeClass?.Name == "IsCreateCopyAttribute");
    }
    public static bool HasMultipartFormDataContentSerializerAttribute(IMethodSymbol method)
    {
        return method.GetAttributes()
            .Any(a => a.AttributeClass?.Name == "IsMultipartFormDataContentSerializerAttribute");
    }

    public static PropertyGeneric[] GetProperties(ITypeSymbol typeSymbol, bool generic = false)
    {
        var props = typeSymbol.GetMembers().OfType<IPropertySymbol>()
            .Where(p =>
                p.GetMethod != null &&
                p.SetMethod != null &&
                p.GetAttributes().Any(a => a.ToString().EndsWith("NotMappedAttribute")) == false)
            .Select(p => new PropertyGeneric(p, (typeSymbol is INamedTypeSymbol named && named.IsGenericType) || generic))
            .ToArray();

        PropertyGeneric[] allProps;
        if (typeSymbol.BaseType != null && typeSymbol.BaseType.Name != "Object")
        {
            var baseProps = GetProperties(typeSymbol.BaseType, true);
            allProps = baseProps.Concat(props).ToArray();
        }
        else
        {
            allProps = props;
        }

        if (typeSymbol is INamedTypeSymbol namedTypesymbol)
        {
            var ctor = namedTypesymbol.InstanceConstructors
                .Where(c => c.Parameters.Length > 0)
                .OrderByDescending(c => c.Parameters.Length)
                .FirstOrDefault();

            if (ctor != null && ctor.Parameters.Length > 0)
            {
                var orderedProps = new List<PropertyGeneric>();
                var remainingProps = allProps.ToList();

                foreach (var param in ctor.Parameters)
                {
                    var match = remainingProps.FirstOrDefault(p =>
                        string.Equals(p.Property.Name, param.Name, StringComparison.OrdinalIgnoreCase));
                    if (match != null)
                    {
                        orderedProps.Add(match);
                        remainingProps.Remove(match);
                    }
                }

                orderedProps.AddRange(remainingProps);
                return orderedProps.ToArray();
            }
        }

        return allProps;
    }


    // Bound the wire contract to the constructor. Body-only properties must not
    // change the schema or add bytes the reader cannot consume.
    public static PropertyGeneric[] GetWireProperties(ITypeSymbol typeSymbol)
    {
        if (typeSymbol is not INamedTypeSymbol { IsRecord: true } record)
            return GetProperties(typeSymbol);

        var properties = GetProperties(record);
        var constructor = GetWireRecordConstructor(record);
        if (constructor == null)
            return Array.Empty<PropertyGeneric>();

        var result = new List<PropertyGeneric>();
        foreach (var parameter in constructor.Parameters)
        {
            var property = properties.FirstOrDefault(p =>
                !p.Property.IsStatic &&
                !p.Property.IsIndexer &&
                string.Equals(p.Property.Name, parameter.Name, StringComparison.OrdinalIgnoreCase) &&
                SymbolEqualityComparer.Default.Equals(p.Property.Type, parameter.Type));
            if (property != null)
                result.Add(property);
        }
        return result.ToArray();
    }

    public static IMethodSymbol? GetWireRecordConstructor(INamedTypeSymbol record)
    {
        return record.InstanceConstructors
            .Where(c => c.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal)
            .Where(c => c.Parameters.Length != 1 ||
                !SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, record))
            .OrderByDescending(c => c.Parameters.Length)
            .ThenBy(c => c.ToDisplayString(), StringComparer.Ordinal)
            .FirstOrDefault();
    }

    public static string? GetWireRecordError(ITypeSymbol typeSymbol)
    {
        if (typeSymbol is not INamedTypeSymbol { IsRecord: true } record)
            return null;

        var properties = GetWireProperties(record);
        var constructor = GetWireRecordConstructor(record);
        var errors = GetProperties(record)
            .Where(p => !properties.Any(w => SymbolEqualityComparer.Default.Equals(w.Property, p.Property)))
            .Select(p => $"'{p.Property.Name}' is not a constructor-backed property. Put it in the record constructor or mark it NotMapped.")
            .Distinct()
            .ToList();

        if (constructor == null || properties.Length != constructor.Parameters.Length)
            errors.Add("The selected constructor must have a serializable property for each parameter.");

        return errors.Count == 0 ? null : $"{record.ToDisplayString()}: {string.Join(" ", errors)}";
    }

    public static void ReportWireRecordError(
        ITypeSymbol typeSymbol, SourceProductionContext context, HashSet<ITypeSymbol> reported)
    {
        var error = GetWireRecordError(typeSymbol);
        if (error == null || !reported.Add(typeSymbol))
            return;

        context.AddSource($"Gapi_RecordError.{GetName(typeSymbol)}.g.cs", $"#error gAPI.AutoSerializer: {error}");
    }

    public static string GetFullTypeName(ITypeSymbol typeSymbol, Action<INamedTypeSymbol> reg)
    {
        if (typeSymbol is INamedTypeSymbol namedTypeSymbol)
        {
            return GetFullTypeName(namedTypeSymbol, reg);
        }
        return typeSymbol.Name;
    }
    public static string GetFullTypeName(INamedTypeSymbol typeSymbol, Action<INamedTypeSymbol> reg)
    {
        reg(typeSymbol);
        if (typeSymbol.IsGenericType)
        {
            var genericArgs = string.Join(", ", typeSymbol.TypeArguments
                .Where(t => t is INamedTypeSymbol)
                .Select(t => GetFullTypeName((t as INamedTypeSymbol)!, reg)));
            return $"{typeSymbol.Name}<{genericArgs}>";
        }
        return typeSymbol.Name;
    }

    public static string GetName(ITypeSymbol typeSymbol)
    {
        if (typeSymbol is INamedTypeSymbol namedTypeSymbol)
        {
            return GetName(namedTypeSymbol);
        }
        return $"{SerializerSettings.Prefix}{typeSymbol.Name}";
    }
    public static string GetName(INamedTypeSymbol namedTypeSymbol)
    {
        if (namedTypeSymbol.IsGenericType)
        {
            var genericArgs = string.Join("__", namedTypeSymbol.TypeArguments
                .Where(t => t is INamedTypeSymbol)
                .Select(t => GetName((ITypeSymbol)(t as INamedTypeSymbol)!)));
            return $"{SerializerSettings.Prefix}{namedTypeSymbol.Name}__{genericArgs}";
        }
        return $"{SerializerSettings.Prefix}{namedTypeSymbol.Name}";
    }

    public static (ITypeSymbol underlyingType, bool isNullable, bool isNullableT) GetUnderlayingAndNullable(ITypeSymbol type)
    {
        var underlyingType = type;
        var isNullable = type.NullableAnnotation == NullableAnnotation.Annotated;
        var isNullableT = false;

        // Nullable<T> detectie
        if (type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
            type is INamedTypeSymbol nts &&
            nts.TypeArguments.Length == 1)
        {
            underlyingType = nts.TypeArguments[0];
            isNullable = true;
            isNullableT = true;
        }

        return (underlyingType, isNullable, isNullableT);
    }

}