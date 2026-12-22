using System.Globalization;
using System.Security.Cryptography;
using JobTracker.Application.Options;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace JobTracker.Application.Security;

/// <summary>
/// Stores passwords as Argon2id in the standard PHC string format
/// (<c>$argon2id$v=19$m=65536,t=3,p=1$salt$hash</c>). A hash made with other settings, or by the older ASP.NET Core
/// Identity hasher, still verifies and is replaced by a current one at the next successful sign in.
/// </summary>
public sealed class Argon2idPasswordHasher(IOptions<Argon2Options> options) : IPasswordHasher<ApplicationUser>
{
    private const string Prefix = "$argon2id$v=19$";
    private const int SaltSize = 16;
    private const int HashSize = 32;

    private readonly PasswordHasher<ApplicationUser> _legacy = new();

    public string HashPassword(ApplicationUser user, string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var settings = options.Value;
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Argon2Kdf.Derive(password, salt, settings.MemoryKiB, settings.Iterations, settings.Parallelism, HashSize);
        return string.Create(CultureInfo.InvariantCulture,
            $"{Prefix}m={settings.MemoryKiB},t={settings.Iterations},p={settings.Parallelism}${Encode(salt)}${Encode(hash)}");
    }

    public PasswordVerificationResult VerifyHashedPassword(ApplicationUser user, string hashedPassword, string providedPassword)
    {
        ArgumentNullException.ThrowIfNull(hashedPassword);
        ArgumentNullException.ThrowIfNull(providedPassword);
        if (providedPassword.Length == 0)
        {
            return PasswordVerificationResult.Failed;
        }

        if (!hashedPassword.StartsWith("$argon2id$", StringComparison.Ordinal))
        {
            try
            {
                var legacy = _legacy.VerifyHashedPassword(user, hashedPassword, providedPassword);
                return legacy == PasswordVerificationResult.Failed ? PasswordVerificationResult.Failed : PasswordVerificationResult.SuccessRehashNeeded;
            }
            catch (FormatException)
            {
                // Not a hash this app ever wrote.
                return PasswordVerificationResult.Failed;
            }
        }

        if (!TryParse(hashedPassword, out var memory, out var iterations, out var parallelism, out var salt, out var expected))
        {
            return PasswordVerificationResult.Failed;
        }

        var actual = Argon2Kdf.Derive(providedPassword, salt, memory, iterations, parallelism, expected.Length);
        if (!CryptographicOperations.FixedTimeEquals(actual, expected))
        {
            return PasswordVerificationResult.Failed;
        }

        var current = options.Value;
        return memory == current.MemoryKiB && iterations == current.Iterations && parallelism == current.Parallelism
            ? PasswordVerificationResult.Success
            : PasswordVerificationResult.SuccessRehashNeeded;
    }

    private static bool TryParse(string hash, out int memory, out int iterations, out int parallelism, out byte[] salt, out byte[] digest)
    {
        memory = iterations = parallelism = 0;
        salt = digest = [];
        if (!hash.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var parts = hash[Prefix.Length..].Split('$');
        if (parts.Length != 3)
        {
            return false;
        }

        var settings = parts[0].Split(',');
        if (settings.Length != 3
            || !TryNumber(settings[0], "m=", out memory)
            || !TryNumber(settings[1], "t=", out iterations)
            || !TryNumber(settings[2], "p=", out parallelism)
            || memory is < 8 or > 4_194_304 || iterations is < 1 or > 100 || parallelism is < 1 or > 64)
        {
            return false;
        }

        try
        {
            salt = Decode(parts[1]);
            digest = Decode(parts[2]);
        }
        catch (FormatException)
        {
            return false;
        }

        return salt.Length >= 8 && digest.Length >= 16;
    }

    private static bool TryNumber(string text, string label, out int value)
    {
        value = 0;
        return text.StartsWith(label, StringComparison.Ordinal)
            && int.TryParse(text.AsSpan(label.Length), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=');

    private static byte[] Decode(string text) =>
        Convert.FromBase64String(text.PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '='));
}
