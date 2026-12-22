namespace JobTracker.Data.Security;

/// <summary>
/// The signed-in user's vault key is not available (the vault is locked, for example after a restart). The web app
/// sends the user to the unlock page; this exception is what stops any code path that reaches encrypted data without it.
/// </summary>
public sealed class VaultLockedException : InvalidOperationException
{
    public VaultLockedException()
        : base("The vault is locked. Unlock it with your password or vault passphrase first.")
    {
    }
}

/// <summary>Stored data failed to decrypt or is not in the encrypted format: a wrong key, tampering, or a bug.</summary>
public sealed class VaultDataException : InvalidOperationException
{
    public VaultDataException(string message)
        : base(message)
    {
    }

    public VaultDataException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
