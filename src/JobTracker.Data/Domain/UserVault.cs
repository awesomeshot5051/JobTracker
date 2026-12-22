namespace JobTracker.Data.Domain;

/// <summary>
/// One user's key material. The data key that encrypts everything the user stores is random and is never stored as
/// is: it is stored twice, wrapped (AES-256-GCM) by a key derived from the user's passphrase with Argon2id, and by
/// the recovery key the user was shown once. The server cannot unwrap either without the passphrase or recovery key.
/// This table is not tenant-filtered because it is read before sign-in completes (password reset). Only the vault
/// service touches it.
/// </summary>
public class UserVault
{
    public string UserId { get; set; } = "";

    /// <summary>Format of this row, so the scheme can change later without guessing.</summary>
    public int FormatVersion { get; set; } = 1;

    /// <summary>
    /// True when the passphrase is the account password (kept in step with it). False for accounts without one
    /// (social sign-in, passkeys), which have a separate vault passphrase.
    /// </summary>
    public bool TracksPassword { get; set; }

    public byte[] PassphraseSalt { get; set; } = [];

    public int KdfMemoryKiB { get; set; }

    public int KdfIterations { get; set; }

    public int KdfParallelism { get; set; }

    /// <summary>The data key wrapped by the passphrase-derived key.</summary>
    public string PassphraseWrappedKey { get; set; } = "";

    /// <summary>The data key wrapped by the recovery key.</summary>
    public string RecoveryWrappedKey { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset PassphraseChangedAt { get; set; }

    public DateTimeOffset RecoveryKeyCreatedAt { get; set; }
}
