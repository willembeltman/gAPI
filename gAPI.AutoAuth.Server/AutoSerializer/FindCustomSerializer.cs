using Microsoft.CodeAnalysis;
using System;
using System.Collections.Generic;
using System.Linq;

namespace gAPI.AutoSerializer;

public class FindCustomSerializer
{
    public static CustomObject[] GetAllCustomSerializers(INamedTypeSymbol[] allTypes)
    {
        var readMethods = FindMethods(allTypes, Helper.HasSerializerReadAttribute, m => m.ReturnType);
        var writeMethods = FindMethods(allTypes, Helper.HasSerializerWriteAttribute, m => m.Parameters[1].Type);

        var readerByType = ToTypeDictionary(readMethods);

        return writeMethods
            .Select(w =>
            {
                if (!readerByType.TryGetValue(w.Type, out var reader))
                    throw new Exception($"Cannot find IsSerializerRead method for type {w.Type}");

                return new CustomObject
                {
                    Type = w.Type,
                    Writer = w,
                    Reader = reader,
                };
            })
            .ToArray();
    }

    public static CustomObject[] GetAllCustomSpanSerializers(INamedTypeSymbol[] allTypes)
    {
        var writeMethods = FindMethods(allTypes, Helper.HasSpanSerializerWriteAttribute, m => m.Parameters[2].Type);
        var readMethods = FindMethods(allTypes, Helper.HasSpanSerializerReadAttribute, m => m.ReturnType);
        var lengthMethods = FindMethods(allTypes, Helper.HasSpanSerializerLengthAttribute, m => m.Parameters[1].Type);

        var readerByType = ToTypeDictionary(readMethods);
        var lengthByType = ToTypeDictionary(lengthMethods);

        return writeMethods
            .Select(w =>
            {
                if (!readerByType.TryGetValue(w.Type, out var reader))
                    throw new Exception($"Cannot find IsSpanSerializerRead method for type {w.Type}");

                if (!lengthByType.TryGetValue(w.Type, out var length))
                    throw new Exception($"Cannot find IsSpanSerializerLength method for type {w.Type}");

                return new CustomObject
                {
                    Type = w.Type,
                    Writer = w,
                    Reader = reader,
                    Length = length
                };
            })
            .ToArray();
    }

    public static CustomObjectMethod[] GetAllCustomComparers(INamedTypeSymbol[] allTypes) =>
        FindMethods(allTypes, Helper.HasComparerAttribute, m => m.Parameters[0].Type);

    public static CustomObjectMethod[] GetAllCustomCreateCopys(INamedTypeSymbol[] allTypes) =>
        FindMethods(allTypes, Helper.HasCreateCopyAttribute, m => m.Parameters[0].Type);

    public static CustomObjectMethod[] GetAllCustomMultipartFormDataContents(INamedTypeSymbol[] allTypes) =>
        FindMethods(allTypes, Helper.HasMultipartFormDataContentSerializerAttribute, m => m.Parameters[2].Type);

    private static CustomObjectMethod[] FindMethods(
        INamedTypeSymbol[] allTypes,
        Func<IMethodSymbol, bool> predicate,
        Func<IMethodSymbol, ITypeSymbol?> typeSelector)
    {
        return allTypes
            .Where(t => t.TypeKind == TypeKind.Class && t.IsStatic)
            .SelectMany(staticClass => staticClass
                .GetMembers()
                .OfType<IMethodSymbol>()
                .Where(m => m.IsStatic && predicate(m))
                .Select(method => new
                {
                    StaticClass = staticClass,
                    Method = method,
                    Type = typeSelector(method)?.WithNullableAnnotation(NullableAnnotation.None)
                }))
            .Where(x => x.Type != null)
            .Select(x => new CustomObjectMethod(new CustomObjectMethodNull
            {
                StaticClass = x.StaticClass,
                Method = x.Method,
                Type = x.Type!
            }))
            .ToArray();
    }

    private static Dictionary<ISymbol, CustomObjectMethod> ToTypeDictionary(IEnumerable<CustomObjectMethod> methods)
    {
        return methods
            .GroupBy(m => m.Type, SymbolEqualityComparer.Default)
            .ToDictionary(g => g.Key!, g => g.First(), SymbolEqualityComparer.Default);
    }

}
