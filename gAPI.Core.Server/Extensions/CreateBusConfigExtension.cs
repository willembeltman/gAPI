using gAPI.Core.Server.Config;
using Microsoft.Extensions.Configuration;

namespace gAPI.Core.Server.Extensions;

public static class CreateBusConfigExtension
{
    public static ServiceBusConfig CreateBusConfig(this IConfiguration m) // Veranderd naar IConfiguration voor bredere ondersteuning
    {
        // Gebruik .GetValue<int?> of int.TryParse op de stringwaarde
        var maxPackageSizeStr = m.GetSection("MaxPackageSize").Value;
        int? maxPackageSize = int.TryParse(maxPackageSizeStr, out var parsedSize) ? parsedSize : null;

        // Aspire vult dit nu automatisch in omdat de component "ServiceBusConnection" heet in de AppHost
        var connectionString = m.GetConnectionString("ServiceBusConnection")
            ?? m.GetConnectionString("ServiceBus")
            ?? m.GetConnectionString("BusConnection")
            ?? throw new Exception("ServiceBus connectionstring not found in config");

        return new ServiceBusConfig(
            maxPackageSize,
            connectionString)
        {
            ServiceBusProvider = m["ServiceBusProvider"],
            BinaryStreamChunkBytes = m.GetValue("BinaryStreamChunkBytes", gAPI.Core.Helpers.BinaryPayloadChunks.DefaultStreamChunkBytes),
            MaxBinaryItemBytes = m.GetValue("MaxBinaryItemBytes", gAPI.Core.Helpers.BinaryPayloadChunks.DefaultMaxItemBytes)
        }.ResolveProvider();
    }
}
