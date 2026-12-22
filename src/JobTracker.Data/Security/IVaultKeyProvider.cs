namespace JobTracker.Data.Security;

/// <summary>
/// Supplies the unlocked data key of a user for the current request, or null when the vault is locked.
/// The web app keeps the key in server memory only, tied to the user's session. It returns a copy, never a shared array.
/// </summary>
public interface IVaultKeyProvider
{
    byte[]? GetKey(string userId);
}
