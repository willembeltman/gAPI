using gAPI.Core.Client.Config;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace gAPI.Core.Client.Extensions;

public static class CreateServerConfigExtension
{
    public static ClientConfig CreateClientConfig(this IConfiguration m)
    {
        var logLevel = m.GetValue<LogLevel>("Logging:LogLevel:gAPI", LogLevel.Error);
        var config = new ClientConfig(
            m["ApiBackendUrl"] ?? "",
            m["WssBackendUrl"] ?? "",
            int.TryParse(m["MaxPackageSize"], out var maxPackageSize) ? maxPackageSize : null,
            logLevel)
        {
            BinaryStreamChunkBytes = m.GetValue("BinaryStreamChunkBytes", gAPI.Core.Helpers.BinaryPayloadChunks.DefaultStreamChunkBytes),
            MaxBinaryItemBytes = m.GetValue("MaxBinaryItemBytes", gAPI.Core.Helpers.BinaryPayloadChunks.DefaultMaxItemBytes)
        };
        return config;
    }
}
