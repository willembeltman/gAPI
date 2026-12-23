using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace gAPI.Test.NativeAuthentication.Client;

// Test-only, Windows CurrentUser DPAPI. The application uses MAUI SecureStorage
// instead; the file store makes cross-process credential restoration observable.
[SupportedOSPlatform("windows")]
public sealed class ProtectedTestStore(string directory)
{
    public async Task<string?> GetAsync(string key)
    {
        var path = Path.Combine(directory, key);
        if (!File.Exists(path))
            return null;
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(
            await File.ReadAllBytesAsync(path), null, DataProtectionScope.CurrentUser));
    }

    public async Task SetAsync(string key, string value)
    {
        Directory.CreateDirectory(directory);
        await File.WriteAllBytesAsync(Path.Combine(directory, key),
            ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
    }

    public bool Remove(string key)
    {
        var path = Path.Combine(directory, key);
        if (!File.Exists(path))
            return false;
        File.Delete(path);
        return true;
    }
}
