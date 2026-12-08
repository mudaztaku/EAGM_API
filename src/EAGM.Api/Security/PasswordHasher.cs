using System.Security.Cryptography;
using System.Text;

namespace EAGM.Api.Security;

/// <summary>
/// Produces the same value as the old site's
/// FormsAuthentication.HashPasswordForStoringInConfigFile(password, "sha1"):
/// SHA-1 of the UTF-8 bytes, as upper-case hex. Existing passwords in UserManageMent keep working.
/// </summary>
public static class PasswordHasher
{
    public static string Hash(string password)
    {
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(password));
        return Convert.ToHexString(bytes); // upper-case hex
    }

    public static bool Verify(string password, string? storedHash) =>
        storedHash is not null &&
        CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(Hash(password)),
            Encoding.ASCII.GetBytes(storedHash.Trim().ToUpperInvariant()));
}
