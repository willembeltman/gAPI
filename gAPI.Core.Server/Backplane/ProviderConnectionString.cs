namespace gAPI.Core.Server.Backplane;

/// <summary>Extracts optional gAPI prefixes without changing the provider's native connection syntax.</summary>
public static class ProviderConnectionString
{
    public static (string? Provider, string? ConnectionString, string? Cluster) Parse(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return (null, null, null);
        string? provider = null;
        string? cluster = null;
        var remaining = connectionString.TrimStart();
        while (true)
        {
            var separator = remaining.IndexOf(';');
            var prefix = separator < 0 ? remaining : remaining[..separator];
            var equals = prefix.IndexOf('=');
            if (equals < 0) break;
            var key = prefix[..equals].Trim();
            if (!key.Equals("Provider", StringComparison.OrdinalIgnoreCase) &&
                !key.Equals("Cluster", StringComparison.OrdinalIgnoreCase)) break;
            var value = prefix[(equals + 1)..].Trim();
            if (value.Length == 0) throw new ArgumentException($"Empty gAPI connection prefix: {key}.");
            if (key.Equals("Provider", StringComparison.OrdinalIgnoreCase))
            {
                if (provider != null) throw new ArgumentException("Duplicate gAPI Provider prefix.");
                provider = value;
            }
            else
            {
                if (cluster != null) throw new ArgumentException("Duplicate gAPI Cluster prefix.");
                cluster = value;
            }
            remaining = separator < 0 ? "" : remaining[(separator + 1)..].TrimStart();
        }
        if (string.IsNullOrWhiteSpace(remaining))
            throw new ArgumentException("A provider connection string must include a native broker endpoint.");
        return (provider, remaining, cluster);
    }
}
