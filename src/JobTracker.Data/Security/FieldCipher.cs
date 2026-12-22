using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace JobTracker.Data.Security;

/// <summary>
/// The one place that encrypts and decrypts stored values: AES-256-GCM with a fresh random 96-bit nonce per
/// value. A stored value looks like <c>jt1.</c> followed by base64url of nonce, ciphertext, and tag. The
/// <c>jt1</c> prefix is the format version, so a future algorithm can sit next to it and old rows stay readable.
/// Every value is bound to a context string (the user, the row, and the column for stored fields), passed to
/// GCM as associated data: moving a ciphertext to another row, column, or user makes it fail to decrypt.
/// </summary>
public static class FieldCipher
{
    public const string Prefix = "jt1.";
    public const int KeySize = 32;

    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <summary>True when the value has the versioned envelope format (it does not prove the value is authentic).</summary>
    public static bool IsProtected(string? value) => value is not null && value.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>Binds a stored field to its table, column, owner, and row.</summary>
    public static string FieldContext(string table, string column, string userId, Guid rowId) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"jt1|field|{table}|{column}|{userId}|{rowId:D}");

    /// <summary>Binds a wrapped data key to its owner and purpose ("passphrase" or "recovery").</summary>
    public static string KeyContext(string userId, string purpose) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"jt1|key|{userId}|{purpose}");

    public static string Protect(string plaintext, ReadOnlySpan<byte> key, string context)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        var bytes = Encoding.UTF8.GetBytes(plaintext);
        try
        {
            return Prefix + Base64Url.EncodeToString(ProtectBytes(bytes, key, context));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <exception cref="VaultDataException">The value is malformed, was tampered with, or the key or context is wrong.</exception>
    public static string Unprotect(string value, ReadOnlySpan<byte> key, string context)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!IsProtected(value))
        {
            throw new VaultDataException("A stored value is not in the encrypted format.");
        }

        byte[] bytes;
        try
        {
            bytes = UnprotectBytes(Base64Url.DecodeFromChars(value.AsSpan(Prefix.Length)), key, context);
        }
        catch (FormatException ex)
        {
            throw new VaultDataException("A stored value is malformed.", ex);
        }

        try
        {
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>Encrypts raw bytes (used to wrap data keys). Returns nonce, ciphertext, and tag in one array.</summary>
    public static byte[] ProtectBytes(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> key, string context)
    {
        RequireKey(key);
        var blob = new byte[NonceSize + plaintext.Length + TagSize];
        RandomNumberGenerator.Fill(blob.AsSpan(0, NonceSize));
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(
            blob.AsSpan(0, NonceSize),
            plaintext,
            blob.AsSpan(NonceSize, plaintext.Length),
            blob.AsSpan(NonceSize + plaintext.Length, TagSize),
            Encoding.UTF8.GetBytes(context));
        return blob;
    }

    /// <exception cref="VaultDataException">The data was tampered with, or the key or context is wrong.</exception>
    public static byte[] UnprotectBytes(ReadOnlySpan<byte> blob, ReadOnlySpan<byte> key, string context)
    {
        RequireKey(key);
        if (blob.Length < NonceSize + TagSize)
        {
            throw new VaultDataException("A stored value is too short.");
        }

        var length = blob.Length - NonceSize - TagSize;
        var plaintext = new byte[length];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(
                blob[..NonceSize],
                blob.Slice(NonceSize, length),
                blob[(NonceSize + length)..],
                plaintext,
                Encoding.UTF8.GetBytes(context));
            return plaintext;
        }
        catch (CryptographicException ex)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new VaultDataException("A stored value could not be decrypted: wrong key, or the data was changed.", ex);
        }
    }

    /// <summary>Wraps a data key as a storable string.</summary>
    public static string WrapKey(ReadOnlySpan<byte> dataKey, ReadOnlySpan<byte> wrappingKey, string context) =>
        Prefix + Base64Url.EncodeToString(ProtectBytes(dataKey, wrappingKey, context));

    /// <exception cref="VaultDataException">Wrong wrapping key (for example a wrong passphrase) or changed data.</exception>
    public static byte[] UnwrapKey(string wrapped, ReadOnlySpan<byte> wrappingKey, string context)
    {
        ArgumentNullException.ThrowIfNull(wrapped);
        if (!IsProtected(wrapped))
        {
            throw new VaultDataException("The stored key is not in the expected format.");
        }

        try
        {
            var key = UnprotectBytes(Base64Url.DecodeFromChars(wrapped.AsSpan(Prefix.Length)), wrappingKey, context);
            if (key.Length == KeySize)
            {
                return key;
            }

            CryptographicOperations.ZeroMemory(key);
            throw new VaultDataException("The stored key has the wrong size.");
        }
        catch (FormatException ex)
        {
            throw new VaultDataException("The stored key is malformed.", ex);
        }
    }

    private static void RequireKey(ReadOnlySpan<byte> key)
    {
        if (key.Length != KeySize)
        {
            throw new ArgumentException("The key must be 32 bytes.", nameof(key));
        }
    }
}
