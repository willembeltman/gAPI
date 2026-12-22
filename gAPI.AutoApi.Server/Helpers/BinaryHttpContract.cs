using System.Linq;
using gAPI.AutoApi.Server.Models;
using Microsoft.CodeAnalysis;

namespace gAPI.AutoApi.Server.Helpers;

internal static class BinaryHttpContract
{
    public const string Server = "global::gAPI.Core.Server.Http.AutoApiBinary";
    public const string MediaType = "global::gAPI.Core.Helpers.HttpBinaryBody.MediaType";

    public static bool IsStream(TypeHelper? type) =>
        type is { IsNullable: false, Type: INamedTypeSymbol stream } &&
        stream.Name == "Stream" && stream.ContainingNamespace.ToDisplayString() == "System.IO";

    public static bool IsBytes(TypeHelper? type) => type is { IsNullable: false } &&
        (type.Type is IArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_Byte }
            || type.Type is INamedTypeSymbol { Name: "ReadOnlyMemory", TypeArguments.Length: 1 } memory
                && memory.ContainingNamespace.ToDisplayString() == "System"
                && memory.TypeArguments[0].SpecialType == SpecialType.System_Byte);

    public static bool CanHaveBinaryBody(InterfaceMethod method) =>
        !(method.IsList || method.IsListBy || method.IsListNotBy || method.IsRead || method.IsDelete ||
          method.IsFileUpdate || method.IsFileDelete);

    public static InterfaceMethodArgument? RawInput(InterfaceMethod method)
    {
        if (!CanHaveBinaryBody(method)) return null;
        var args = method.Arguments.Where(arg => !arg.ParameterType.IsCancellationToken).ToArray();
        return args.Length == 1 && (IsStream(args[0].ParameterType) || IsBytes(args[0].ParameterType))
            ? args[0] : null;
    }

    public static bool IsInputStream(InterfaceMethodArgument arg, InterfaceMethodArgument? raw) =>
        arg != raw && (arg.ParameterType.IsIAsyncEnumerable || IsStream(arg.ParameterType));

    // The generated endpoint declares its expected multipart file parts, before ASP.NET binds them.
    public static int FormFileCount(InterfaceMethod method, InterfaceMethodArgument? raw) =>
        method.Arguments.Count(arg => arg != raw && (arg.IsIFormFile || IsBinaryForm(method, arg)));

    public static bool IsBinaryForm(InterfaceMethod method, InterfaceMethodArgument arg) =>
        CanHaveBinaryBody(method) && IsBytes(arg.ParameterType);

    public static string InputExpression(InterfaceMethod method, InterfaceMethodArgument arg,
        InterfaceMethodArgument? raw, InterfaceMethodArgument[] streams, string request, string cancellation)
    {
        if (arg == raw)
            return IsStream(arg.ParameterType)
                ? $"{Server}.OpenBody({request})"
                : $"await {Server}.ReadBodyAsync({request}, \"{arg.Name}\", {cancellation})";

        if (IsStream(arg.ParameterType))
            return $"___binaryStream{System.Array.IndexOf(streams, arg)}";
        if (arg.ParameterType.IsIAsyncEnumerable)
        {
            var inner = arg.ParameterType.UnderlayingTypes[0];
            var index = System.Array.IndexOf(streams, arg);
            if (IsBytes(inner))
            {
                var reader = inner.Type is IArrayTypeSymbol ? "ReadBinary" : "ReadBinaryMemory";
                return $"___streams.{reader}({index}, ___streamBinary == true, {Server}.MaxItemBytes({request}), {cancellation})";
            }
            return $"___streams.Read<{inner.Name}>({index})";
        }

        if (IsBinaryForm(method, arg))
            return $"await {Server}.ReadFormFileAsync({arg.Name}, {request}, {cancellation})";
        return arg.Name;
    }

    public static string CreateStreams(InterfaceMethodArgument[] args, string response) =>
        string.Concat(args.Select((arg, index) => IsStream(arg.ParameterType)
            ? $"\n            var ___binaryStream{index} = new global::gAPI.Core.Helpers.BinaryReadStream(___streams.Read<global::System.ReadOnlyMemory<byte>>({index}));\n            {response}.RegisterForDisposeAsync(___binaryStream{index});"
            : ""));

    public static string StreamOutput(InterfaceMethod method, string call, string request, string cancellation)
    {
        var item = method.ResponseType.UnderlayingTypes.FirstOrDefault();
        return IsBytes(item)
            ? $"{Server}.LimitItems({call}, item => item.Length, {Server}.MaxItemBytes({request}), {cancellation})"
            : call;
    }

    public static string BytesExpression(TypeHelper type, string name) =>
        type.Type is IArrayTypeSymbol ? name : name + ".ToArray()";
}
