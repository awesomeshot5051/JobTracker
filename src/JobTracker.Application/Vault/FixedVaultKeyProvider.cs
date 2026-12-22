using JobTracker.Data.Security;

namespace JobTracker.Application.Vault;

/// <summary>A key provider for code that is not a web request (the demo seeder, tests, the setup that converts old rows).</summary>
public sealed class FixedVaultKeyProvider(string ownerId, byte[] key) : IVaultKeyProvider
{
    public byte[]? GetKey(string userId) =>
        string.Equals(userId, ownerId, StringComparison.Ordinal) ? (byte[])key.Clone() : null;
}
