namespace gAPI.Core.Server.Config;

public record ServiceBusConfig(
    int? MaxPackageSize,
    string ConnectionString)
{
    public string? ServiceBusProvider { get; init; }

    public ServiceBusConfig ResolveProvider(string? defaultProvider = null)
    {
        var parsed = gAPI.Core.Server.Backplane.ProviderConnectionString.Parse(ConnectionString);
        if (parsed.Cluster is not null)
            throw new NotSupportedException("The Cluster connection prefix applies to the realtime backplane, not AutoBus.");
        var configuredProvider = string.IsNullOrWhiteSpace(ServiceBusProvider) ? null : ServiceBusProvider.Trim();
        if (configuredProvider is not null && parsed.Provider is not null &&
            !configuredProvider.Equals(parsed.Provider, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Conflicting ServiceBusProvider and Provider= connection prefix.");
        return this with
        {
            ServiceBusProvider = parsed.Provider ?? configuredProvider ?? defaultProvider,
            ConnectionString = parsed.ConnectionString ?? throw new InvalidOperationException("ServiceBus connection string is required.")
        };
    }

    public int BinaryStreamChunkBytes { get; init; } = gAPI.Core.Helpers.BinaryPayloadChunks.DefaultStreamChunkBytes;

    public int BinaryItemPackageSize =>
        (int)Math.Min(MaxPackageSize ?? 512 * 1024, (long)BinaryStreamChunkBytes + 1024);

    public int MaxBinaryItemBytes { get; init; } = gAPI.Core.Helpers.BinaryPayloadChunks.DefaultMaxItemBytes;
}