namespace gAPI.AutoBus.Models;

internal static class BinaryBusMethod
{
    internal static bool IsBinary(TypeHelper type) => !type.IsNullable &&
        (type.Type is Microsoft.CodeAnalysis.IArrayTypeSymbol array && array.Rank == 1 &&
            array.ElementType.SpecialType == Microsoft.CodeAnalysis.SpecialType.System_Byte ||
         type.Type is Microsoft.CodeAnalysis.INamedTypeSymbol memory && memory.Name == "ReadOnlyMemory" &&
            memory.ContainingNamespace.ToDisplayString() == "System" && memory.TypeArguments.Length == 1 &&
            memory.TypeArguments[0].SpecialType == Microsoft.CodeAnalysis.SpecialType.System_Byte);

    internal static bool IsFormFile(TypeHelper type) =>
        type.Type.Name == "IFormFile" && type.Type.ContainingNamespace.ToDisplayString() == "Microsoft.AspNetCore.Http";

    internal static bool HasFormFile(InterfaceMethod method) => !method.ResponseType.IsVoid &&
        System.Linq.Enumerable.Any(method.Arguments, arg => IsFormFile(arg.ParameterType));

    internal static bool IsBinarySequence(TypeHelper type) =>
        type.IsIAsyncEnumerable && IsBinary(type.UnderlayingTypes[0]);

    internal static bool IsPacked(InterfaceMethod method) => !method.ResponseType.IsVoid &&
        (System.Linq.Enumerable.Any(method.Arguments, arg => IsBinary(arg.ParameterType) || IsBinarySequence(arg.ParameterType)) ||
         ((method.ResponseType.IsTaskT || method.ResponseType.IsIAsyncEnumerable) &&
            IsBinary(method.ResponseType.UnderlayingTypes[0])));
}
