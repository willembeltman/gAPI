using gAPI.Core.Extensions;
using gAPI.Core.Server.Entities;
using Microsoft.AspNetCore.Identity;
using System.Security.Cryptography;
using System.Text;

namespace gAPI.Core.Server.Authentication;

internal static class StoredPassword<TUser> where TUser : AuthUser
{
    private static readonly PasswordHasher<TUser> Hasher = new();

    internal static string Hash(TUser user, string password) => Hasher.HashPassword(user, password);

    internal static PasswordVerificationResult Verify(TUser user, string password)
    {
        var stored = user.PasswordHash;
        if (string.IsNullOrEmpty(stored))
            return PasswordVerificationResult.Failed;

        if (stored.Length == 64 && stored.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
            return CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(stored), Encoding.ASCII.GetBytes(StringHelper.HashString(password)))
                ? PasswordVerificationResult.SuccessRehashNeeded : PasswordVerificationResult.Failed;

        try { return Hasher.VerifyHashedPassword(user, stored, password); }
        catch (FormatException) { return PasswordVerificationResult.Failed; }
    }
}
