namespace JobTracker.Data.Domain;

/// <summary>A user-owned row with encrypted columns. The row id and owner are part of what each value is bound to.</summary>
public interface IEncryptedEntity : ITenantOwned
{
    Guid Id { get; }
}

/// <summary>
/// An entity that keeps a few non-text values inside one encrypted text column. <see cref="Unpack"/> runs after
/// the column is decrypted to fill the typed properties again.
/// </summary>
public interface IPackedEntity
{
    void Unpack();
}
