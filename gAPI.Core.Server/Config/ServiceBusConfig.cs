namespace gAPI.Core.Server.Config;

public record ServiceBusConfig(
    int? MaxPackageSize,
    string ConnectionString)
{
    public int BinaryStreamChunkBytes { get; init; } = gAPI.Core.Helpers.BinaryPayloadChunks.DefaultStreamChunkBytes;

    public int BinaryItemPackageSize =>
        (int)Math.Min(MaxPackageSize ?? 512 * 1024, (long)BinaryStreamChunkBytes + 1024);

    public int MaxBinaryItemBytes { get; init; } = gAPI.Core.Helpers.BinaryPayloadChunks.DefaultMaxItemBytes;
}