using System.Security.Cryptography;

namespace JobTracker.Application.Vault;

public enum PendingVaultChangeKind
{
    /// <summary>A new vault: the data key and both wraps are ready, nothing is stored yet.</summary>
    Setup,

    /// <summary>A replacement recovery key for an existing vault.</summary>
    NewRecoveryKey,
}

/// <summary>
/// A vault change that is prepared but not stored: the recovery key has been shown and the user must type it back before
/// it is committed. It exists only in server memory, so closing the tab simply abandons it.
/// </summary>
public sealed class PendingVaultChange : IDisposable
{
    public required PendingVaultChangeKind Kind { get; init; }

    public required string UserId { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>The recovery key in its display form, shown once on the setup page.</summary>
    public required string RecoveryKeyText { get; init; }

    public required string RecoveryWrappedKey { get; init; }

    /// <summary>Only for <see cref="PendingVaultChangeKind.Setup"/>.</summary>
    public byte[]? DataKey { get; private set; }

    public byte[]? PassphraseSalt { get; init; }

    public int KdfMemoryKiB { get; init; }

    public int KdfIterations { get; init; }

    public int KdfParallelism { get; init; }

    public string? PassphraseWrappedKey { get; init; }

    public bool TracksPassword { get; init; }

    public void SetDataKey(byte[] key) => DataKey = key;

    public void Dispose()
    {
        if (DataKey is not null)
        {
            CryptographicOperations.ZeroMemory(DataKey);
            DataKey = null;
        }
    }
}
