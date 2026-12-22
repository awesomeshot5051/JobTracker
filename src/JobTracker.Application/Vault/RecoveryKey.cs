using System.Security.Cryptography;
using System.Text;

namespace JobTracker.Application.Vault;

/// <summary>
/// The recovery key: 160 random bits shown as eight groups of four characters (<c>ABCD-EFGH-...</c>). It opens the vault if the password or
/// passphrase is lost. It is high entropy, so it needs no slow hashing; a fast HKDF turns it into the wrapping key.
/// </summary>
public static class RecoveryKey
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    public const int Bytes = 20;

    public static byte[] Generate() => RandomNumberGenerator.GetBytes(Bytes);

    /// <summary>The display form: 32 characters in groups of four.</summary>
    public static string Format(ReadOnlySpan<byte> key)
    {
        var chars = new StringBuilder(40);
        int buffer = 0, bits = 0, count = 0;
        foreach (var b in key)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                if (count > 0 && count % 4 == 0)
                {
                    chars.Append('-');
                }

                chars.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
                count++;
            }
        }

        return chars.ToString();
    }

    /// <summary>Reads what the user typed (any case, with or without dashes and spaces). Returns null when it cannot be a recovery key.</summary>
    public static byte[]? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var clean = text.Where(c => c is not ('-' or ' ' or '\t' or '\r' or '\n')).Select(char.ToUpperInvariant).ToArray();
        if (clean.Length != Bytes * 8 / 5)
        {
            return null;
        }

        var result = new byte[Bytes];
        int buffer = 0, bits = 0, index = 0;
        foreach (var c in clean)
        {
            var value = Alphabet.IndexOf(c, StringComparison.Ordinal);
            if (value < 0)
            {
                return null;
            }

            buffer = (buffer << 5) | value;
            bits += 5;
            if (bits >= 8)
            {
                result[index++] = (byte)((buffer >> (bits - 8)) & 0xFF);
                bits -= 8;
            }
        }

        return result;
    }

    /// <summary>The key that wraps the vault key. Bound to the user, so one user's recovery key can never open another's vault.</summary>
    public static byte[] DeriveWrappingKey(ReadOnlySpan<byte> recoveryKey, string userId)
    {
        var output = new byte[32];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, recoveryKey, output, Encoding.UTF8.GetBytes(userId), "jobtracker/recovery-kek/v1"u8);
        return output;
    }
}
