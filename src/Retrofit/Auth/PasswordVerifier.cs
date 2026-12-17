using System.Security.Cryptography;
using System.Text;

namespace Retrofit.Auth;

/// Checks a password against a stored `{id}hash` the way Spring's delegating encoder did: `{bcrypt}` with a `$2a$`,
/// `$2b$` or `$2y$` hash, and `{noop}` for plain text. Any other form, or a hash that is not valid, matches nothing.
internal static class PasswordVerifier
{
    private const string Bcrypt = "{bcrypt}";
    private const string Noop = "{noop}";

    // Verified when no user matched, so a login for an unknown email costs what one for a known email costs.
    private static readonly Lazy<string> TimingGuard = new(() => BCrypt.Net.BCrypt.HashPassword("timing-guard", 10));

    public static bool Verify(string password, string stored)
    {
        if (stored.StartsWith(Bcrypt, StringComparison.Ordinal))
        {
            try
            {
                return BCrypt.Net.BCrypt.Verify(password, stored[Bcrypt.Length..]);
            }
            catch (Exception error) when (error is BCrypt.Net.SaltParseException or ArgumentException)
            {
                return false;
            }
        }

        if (stored.StartsWith(Noop, StringComparison.Ordinal))
        {
            return CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(password), Encoding.UTF8.GetBytes(stored[Noop.Length..]));
        }

        return false;
    }

    /// The cost of a check with no stored hash to compare against.
    public static void SpendTheCostOfACheck(string password) => BCrypt.Net.BCrypt.Verify(password, TimingGuard.Value);
}
