using System.Reflection;
using System.Text;

namespace gAPI.Core.Server.Fabric;

/// <summary>Bounded, display-only metadata for the Fabric diagnostics.</summary>
public static class FabricConnectionDisplayName
{
    private static readonly byte[] LocalName = Encoding.ASCII.GetBytes(Clean(Assembly.GetEntryAssembly()?.GetName().Name ?? ""));

    internal static void WriteLocal(BinaryWriter writer)
    {
        writer.Write((byte)LocalName.Length);
        writer.Write(LocalName);
    }

    public static string? Read(BinaryReader reader)
    {
        var length = reader.ReadByte();
        Span<byte> bytes = stackalloc byte[length];
        reader.BaseStream.ReadExactly(bytes);
        var name = Clean(Encoding.ASCII.GetString(bytes));
        return name.Length == 0 ? null : name;
    }

    // Only keep printable label characters. Never put control codes supplied by a peer on the console.
    private static string Clean(string name)
        => new string(name.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or ' ')
            .Take(80).ToArray()).Trim();
}
