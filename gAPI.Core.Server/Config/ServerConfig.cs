using gAPI.Core.Server.Dashboard;

namespace gAPI.Core.Server.Config;

public record ServerConfig(
    string FrontendUrl,
    int? MaxPackageSize = null,
    string? DefaultConnectionString = null,
    string? StorageConnectionString = null,
    string? FabricConnectionString = null,
    bool UseMemoryDatabase = false,
    int LoginMaxAttempt = 5,
    long LoginMaxAttemptTimeout = 15,
    int RegisterMaxAttempt = 5,
    long RegisterMaxAttemptTimeout = 24 * 7 * 52, // 8736
    int ForgetPasswordMaxAttempt = 5,
    long ForgetPasswordMaxAttemptTimeout = 24,
    int ChangePasswordMaxAttempt = 5,
    long ChangePasswordMaxAttemptTimeout = 24,
    int ShortHoursAgo = -1,
    int LongHoursAgo = -72
) : IDashboardName
{

    public int BinaryStreamChunkBytes { get; init; } = gAPI.Core.Helpers.BinaryPayloadChunks.DefaultStreamChunkBytes;

    public int MaxBinaryItemBytes { get; init; } = gAPI.Core.Helpers.BinaryPayloadChunks.DefaultMaxItemBytes;

    public string? BackplaneConnectionString { get; init; }
    public string? BackplaneProvider { get; init; }
    public string? BackplaneClusterName { get; init; }

    public int AuthenticationTokenCacheSeconds { get; init; }

    public bool QuietPrematureWebSocketClose { get; init; }

    public string DashboardName => $"FrontendUrl {FrontendUrl}";
}