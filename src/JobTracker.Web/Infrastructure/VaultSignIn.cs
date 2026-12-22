using System.Security.Cryptography;
using JobTracker.Application.Vault;

namespace JobTracker.Web.Infrastructure;

/// <summary>Opens the vault right after a correct password, for accounts whose vault passphrase is their password.</summary>
public sealed class VaultSignIn(VaultService vaults, VaultSessionStore store, VaultSessionAccessor accessor)
{
    /// <summary>
    /// Call only after the password was verified. Does nothing when the account has no vault yet or has a separate
    /// vault passphrase (the user then meets the unlock page).
    /// </summary>
    public async Task UnlockWithPasswordAsync(string userId, string password, CancellationToken cancellationToken = default)
    {
        accessor.Lock();
        var vault = await vaults.LoadAsync(userId, cancellationToken);
        if (vault is not { TracksPassword: true })
        {
            return;
        }

        var key = VaultService.TryUnlock(vault, password);
        if (key is null)
        {
            return;
        }

        try
        {
            accessor.Attach(store.Unlock(userId, key));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
