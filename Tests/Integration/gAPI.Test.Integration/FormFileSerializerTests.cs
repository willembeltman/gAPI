using gAPI.Core.Client.Razor;
using gAPI.Core.Server.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace gAPI.Test.Integration;

public class FormFileSerializerTests
{
    private delegate void SpanWrite(ref Span<byte> span, ref int offset, IFormFile file);
    private delegate int SpanLength(ref int offset, IFormFile file);
    private delegate IFormFile SpanRead(ReadOnlySpan<byte> span, ref int offset, int maxBufferSize);

    [Fact]
    public void BrowserFileLimitUsesTheBinaryItemLimitNotThePacketLimit()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MaxBinaryItemBytes"] = "7340032",
            ["MaxPackageSize"] = "524288"
        }).Build();

        Assert.Equal(7 * 1024 * 1024, ToFormFileExtension.GetMaxUploadBytes(config));
        Assert.Equal(64 * 1024 * 1024, ToFormFileExtension.GetMaxUploadBytes(new ConfigurationBuilder().Build()));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(32)]
    [InlineData(123456)]
    public void ClientSpanSerializerCanBeReadByServer(int length)
    {
        var client = typeof(ItemDataSource<,>).Assembly.GetType("gAPI.Core.Serializers.IFormFileSerializer")!;
        var server = typeof(AuthenticationStateMapping<,>).Assembly.GetType("gAPI.Core.Serializers.IFormFileSerializer")!;
        var write = client.GetMethod("Write", [typeof(Span<byte>).MakeByRefType(), typeof(int).MakeByRefType(), typeof(IFormFile)])!.CreateDelegate<SpanWrite>();
        var getLength = client.GetMethod("GetMessageLength")!.CreateDelegate<SpanLength>();
        var read = server.GetMethod("ReadIFormFile", [typeof(ReadOnlySpan<byte>), typeof(int).MakeByRefType(), typeof(int)])!.CreateDelegate<SpanRead>();

        var bytes = new byte[length];
        new Random(42).NextBytes(bytes);
        using var stream = new MemoryStream(bytes);
        IFormFile file = new Microsoft.AspNetCore.Http.FormFile(stream, 0, bytes.Length, "file", "test.png")
        {
            Headers = new Microsoft.AspNetCore.Http.HeaderDictionary(),
            ContentType = "image/png",
            ContentDisposition = "form-data; name=file; filename=test.png"
        };
        var offset = 0;
        var size = getLength(ref offset, file);
        var buffer = new byte[size];
        Span<byte> span = buffer;
        offset = 0;
        write(ref span, ref offset, file);
        Assert.Equal(size, offset);

        offset = 0;
        var restored = read(buffer, ref offset, 512 * 1024);
        Assert.Equal(size, offset);
        Assert.Equal(file.FileName, restored.FileName);
        Assert.Equal(file.ContentType, restored.ContentType);
        using var result = new MemoryStream();
        restored.CopyTo(result);
        Assert.Equal(bytes, result.ToArray());
    }
}